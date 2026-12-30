using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("Home Start Panel")]
[assembly: AssemblyProduct("Home Start Panel")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace HomeDashboardPanel
{
    public class UpdateCheckResult
    {
        public bool Success;
        public bool HasUpdate;
        public string CurrentVersion;
        public string LatestVersion;
        public string TagName;
        public string DownloadUrl;
        public string Sha256Url;
        public string ReleasePageUrl;
        public string Error;
    }

    public static class AppUpdater
    {
        public const string CurrentVersion = "1.0.0";
        public const string GitHubRepo = "Ghosterbeef/home-start-panel";
        public const string AssetFileName = "HomeDashboardPanel.exe";
        public const string ChecksumFileName = "SHA256SUMS.txt";

        internal static void EnsureTls12()
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
            }
            catch { }
        }

        private static string NormalizeVersionStr(string tag)
        {
            string s = (tag ?? "").Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(1);
            int dash = s.IndexOf('-');
            if (dash > 0) s = s.Substring(0, dash);
            return s.Trim();
        }

        public static bool IsNewerVersion(string latestStr, string currentStr)
        {
            Version latest, current;
            if (Version.TryParse(NormalizeVersionStr(latestStr), out latest) &&
                Version.TryParse(NormalizeVersionStr(currentStr), out current))
            {
                return latest > current;
            }
            return false;
        }

        internal static bool IsAllowedGitHubUrl(string url)
        {
            try
            {
                var uri = new Uri(url);
                if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return false;
                string host = uri.Host.ToLowerInvariant();
                return host == "github.com"
                    || host == "api.github.com"
                    || host.EndsWith(".githubusercontent.com");
            }
            catch { return false; }
        }

        internal static HttpWebRequest CreateNoCacheRequest(string url, string method, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "HomeStartPanel/" + CurrentVersion;
            req.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.NoCacheNoStore);
            req.Headers[HttpRequestHeader.CacheControl] = "no-cache";
            req.Headers[HttpRequestHeader.Pragma] = "no-cache";
            return req;
        }

        internal static bool CheckAssetExists(string url)
        {
            try
            {
                if (!IsAllowedGitHubUrl(url)) return false;
                var req = CreateNoCacheRequest(url, "HEAD", 8000);
                req.AllowAutoRedirect = false;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    return code == 200 || (code >= 300 && code < 400);
                }
            }
            catch (WebException wex)
            {
                var hresp = wex.Response as HttpWebResponse;
                if (hresp != null)
                {
                    int code = (int)hresp.StatusCode;
                    return code == 200 || (code >= 300 && code < 400);
                }
                return false;
            }
            catch { return false; }
        }

        private static UpdateCheckResult CheckLatestViaRedirect()
        {
            try
            {
                string url = "https://github.com/" + GitHubRepo + "/releases/latest";
                var req = CreateNoCacheRequest(url, "HEAD", 8000);
                req.AllowAutoRedirect = false;

                string loc = null;
                int code = 0;
                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        code = (int)resp.StatusCode;
                        loc = resp.Headers["Location"];
                    }
                }
                catch (WebException wex)
                {
                    var hresp = wex.Response as HttpWebResponse;
                    if (hresp != null)
                    {
                        code = (int)hresp.StatusCode;
                        loc = hresp.Headers["Location"];
                    }
                    else
                    {
                        return null;
                    }
                }

                if (code >= 300 && code < 400 && !string.IsNullOrEmpty(loc))
                {
                    int idx = loc.IndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0)
                    {
                        string tag = loc.Substring(idx + "/releases/tag/".Length);
                        int cut = tag.IndexOfAny(new[] { '?', '#', '/' });
                        if (cut >= 0) tag = tag.Substring(0, cut);
                        tag = Uri.UnescapeDataString(tag).Trim();

                        string latestVer = NormalizeVersionStr(tag);
                        if (!string.IsNullOrEmpty(tag) && !string.IsNullOrEmpty(latestVer))
                        {
                            string escTag = Uri.EscapeDataString(tag);
                            var res = new UpdateCheckResult
                            {
                                CurrentVersion = CurrentVersion,
                                TagName = tag,
                                LatestVersion = latestVer,
                                ReleasePageUrl = "https://github.com/" + GitHubRepo + "/releases/tag/" + escTag,
                                DownloadUrl = "https://github.com/" + GitHubRepo + "/releases/download/" + escTag + "/" + AssetFileName,
                                Sha256Url = "https://github.com/" + GitHubRepo + "/releases/download/" + escTag + "/" + ChecksumFileName,
                                Success = true
                            };
                            bool isNewer = IsNewerVersion(latestVer, CurrentVersion);
                            if (isNewer && !CheckAssetExists(res.DownloadUrl))
                            {
                                res.HasUpdate = false;
                                res.Error = "Релиз " + tag + " ещё собирается на GitHub";
                            }
                            else
                            {
                                res.HasUpdate = isNewer;
                            }
                            return res;
                        }
                    }
                    else if (loc.TrimEnd('/').EndsWith("/releases", StringComparison.OrdinalIgnoreCase))
                    {
                        return new UpdateCheckResult
                        {
                            CurrentVersion = CurrentVersion,
                            LatestVersion = CurrentVersion,
                            Success = true,
                            HasUpdate = false,
                            Error = "Релизы ещё не опубликованы"
                        };
                    }
                }
            }
            catch { }
            return null;
        }

        public static UpdateCheckResult CheckLatest()
        {
            EnsureTls12();
            var fast = CheckLatestViaRedirect();
            if (fast != null) return fast;

            var res = new UpdateCheckResult { CurrentVersion = CurrentVersion };
            try
            {
                string url = "https://api.github.com/repos/" + GitHubRepo + "/releases/latest";
                var req = CreateNoCacheRequest(url, "GET", 8000);
                req.Accept = "application/vnd.github+json";

                string json;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    json = reader.ReadToEnd();
                }

                var ser = new JavaScriptSerializer();
                var root = ser.Deserialize<Dictionary<string, object>>(json);
                if (root == null)
                {
                    res.Error = "Пустой ответ GitHub API";
                    return res;
                }

                string tag = root.ContainsKey("tag_name") && root["tag_name"] != null ? Convert.ToString(root["tag_name"]) : "";
                string htmlUrl = root.ContainsKey("html_url") && root["html_url"] != null ? Convert.ToString(root["html_url"]) : "";
                string latestVer = NormalizeVersionStr(tag);

                res.TagName = tag;
                res.LatestVersion = latestVer;
                res.ReleasePageUrl = htmlUrl;

                if (root.ContainsKey("assets") && root["assets"] is IEnumerable)
                {
                    foreach (var item in (IEnumerable)root["assets"])
                    {
                        var asset = item as Dictionary<string, object>;
                        if (asset == null) continue;
                        string name = asset.ContainsKey("name") && asset["name"] != null ? Convert.ToString(asset["name"]) : "";
                        string dl = asset.ContainsKey("browser_download_url") && asset["browser_download_url"] != null ? Convert.ToString(asset["browser_download_url"]) : "";
                        if (name.Equals(AssetFileName, StringComparison.OrdinalIgnoreCase))
                            res.DownloadUrl = dl;
                        else if (name.Equals(ChecksumFileName, StringComparison.OrdinalIgnoreCase))
                            res.Sha256Url = dl;
                    }
                }

                res.Success = true;
                res.HasUpdate = !string.IsNullOrEmpty(latestVer) && !string.IsNullOrEmpty(res.DownloadUrl) && IsNewerVersion(latestVer, CurrentVersion);
                return res;
            }
            catch (WebException wex)
            {
                var hresp = wex.Response as HttpWebResponse;
                if (hresp != null && hresp.StatusCode == HttpStatusCode.NotFound)
                {
                    res.Success = true;
                    res.HasUpdate = false;
                    res.LatestVersion = CurrentVersion;
                    res.Error = "Релизы ещё не опубликованы";
                    return res;
                }
                res.Error = wex.Message;
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                return res;
            }
        }

        internal static string ComputeSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        internal static string FetchExpectedSha256(string shaUrl, string assetName)
        {
            if (string.IsNullOrEmpty(shaUrl) || !IsAllowedGitHubUrl(shaUrl)) return null;
            EnsureTls12();
            var req = CreateNoCacheRequest(shaUrl, "GET", 8000);
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed)) continue;
                    if (trimmed.IndexOf(assetName, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var parts = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 1 && parts[0].Length == 64)
                            return parts[0].ToLowerInvariant();
                    }
                }
            }
            return null;
        }

        public static string DownloadAndVerify(UpdateCheckResult info)
        {
            if (info == null || string.IsNullOrEmpty(info.DownloadUrl))
                throw new Exception("В релизе не найден файл " + AssetFileName);
            if (!IsAllowedGitHubUrl(info.DownloadUrl))
                throw new Exception("Недопустимый URL загрузки");

            EnsureTls12();
            string exePath = Process.GetCurrentProcess().MainModule.FileName;
            string dir = System.IO.Path.GetDirectoryName(exePath);
            string newPath = System.IO.Path.Combine(dir, AssetFileName + ".new");

            try { if (File.Exists(newPath)) File.Delete(newPath); } catch { }

            var req = CreateNoCacheRequest(info.DownloadUrl, "GET", 30000);
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            using (var fs = new FileStream(newPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.CopyTo(fs);
            }

            var fi = new FileInfo(newPath);
            if (!fi.Exists || fi.Length < 32768)
                throw new Exception("Загруженный файл повреждён (слишком малый размер)");

            byte[] hdr = new byte[2];
            using (var fs = File.OpenRead(newPath))
                fs.Read(hdr, 0, 2);
            if (hdr[0] != 0x4D || hdr[1] != 0x5A)
                throw new Exception("Загруженный файл не является исполняемым файлом Windows");

            if (!string.IsNullOrEmpty(info.Sha256Url))
            {
                string expected = FetchExpectedSha256(info.Sha256Url, AssetFileName);
                if (!string.IsNullOrEmpty(expected))
                {
                    string actual = ComputeSha256(newPath);
                    if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(newPath); } catch { }
                        throw new Exception("Контрольная сумма SHA-256 не совпала");
                    }
                }
            }

            return newPath;
        }

        public static void LaunchSwapScriptAndExit(string newExePath, Action onShutdown)
        {
            string exePath = Process.GetCurrentProcess().MainModule.FileName;
            string dir = System.IO.Path.GetDirectoryName(exePath);
            string bakPath = exePath + ".bak";
            string scriptPath = System.IO.Path.Combine(dir, "_apply_update.ps1");
            int curPid = Process.GetCurrentProcess().Id;

            string ps =
                "$oldPid = " + curPid + "\r\n" +
                "$exe = '" + exePath.Replace("'", "''") + "'\r\n" +
                "$new = '" + newExePath.Replace("'", "''") + "'\r\n" +
                "$bak = '" + bakPath.Replace("'", "''") + "'\r\n" +
                "$self = '" + scriptPath.Replace("'", "''") + "'\r\n" +
                "try { Wait-Process -Id $oldPid -Timeout 15 -ErrorAction SilentlyContinue } catch {}\r\n" +
                "Start-Sleep -Milliseconds 350\r\n" +
                "$ok = $false\r\n" +
                "for ($i = 0; $i -lt 12; $i++) {\r\n" +
                "    try {\r\n" +
                "        if (Test-Path $bak) { Remove-Item -Force $bak -ErrorAction SilentlyContinue }\r\n" +
                "        if (Test-Path $exe) { Move-Item -Force $exe $bak }\r\n" +
                "        Move-Item -Force $new $exe\r\n" +
                "        $ok = $true\r\n" +
                "        break\r\n" +
                "    } catch {\r\n" +
                "        if (-not (Test-Path $exe) -and (Test-Path $bak)) { Move-Item -Force $bak $exe -ErrorAction SilentlyContinue }\r\n" +
                "        Start-Sleep -Milliseconds 300\r\n" +
                "    }\r\n" +
                "}\r\n" +
                "if ($ok) {\r\n" +
                "    Start-Process -FilePath $exe\r\n" +
                "    Start-Sleep -Milliseconds 600\r\n" +
                "    Remove-Item -Force $bak -ErrorAction SilentlyContinue\r\n" +
                "}\r\n" +
                "Remove-Item -Force $self -ErrorAction SilentlyContinue\r\n";

            File.WriteAllText(scriptPath, ps, new UTF8Encoding(false));

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + scriptPath + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);

            if (onShutdown != null) onShutdown();
        }
    }

    public static class LockScreenWidgetManager
    {
        public const string ZipAssetFileName = "LockScreenWidget.zip";
        public const string PackageName = "HomeStartPanel.LockScreenWidget";

        public static string GetInstallDir()
        {
            string exeDir = System.IO.Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName);
            return System.IO.Path.Combine(exeDir, "LockScreenWidget");
        }

        public static bool IsDeveloperModeEnabled()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock"))
                {
                    if (key == null) return false;
                    object val = key.GetValue("AllowDevelopmentWithoutDevLicense");
                    return val != null && Convert.ToInt32(val) == 1;
                }
            }
            catch { return false; }
        }

        public static bool IsInstalled()
        {
            try
            {
                string dir = GetInstallDir();
                return File.Exists(System.IO.Path.Combine(dir, "HomeStartPanelWidget.exe"))
                    && File.Exists(System.IO.Path.Combine(dir, "AppxManifest.xml"));
            }
            catch { return false; }
        }

        public static string GetInstalledSha256()
        {
            try
            {
                string p = System.IO.Path.Combine(GetInstallDir(), "installed_sha256.txt");
                if (File.Exists(p)) return (File.ReadAllText(p, Encoding.UTF8) ?? "").Trim().ToLowerInvariant();
            }
            catch { }
            return "";
        }

        public static void OpenDeveloperSettings()
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:developers") { UseShellExecute = true }); } catch { }
        }

        public static void OpenLockScreenSettings()
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:lockscreen") { UseShellExecute = true }); } catch { }
        }

        private static int RunHiddenPowerShell(string script, int timeoutMs, out string stdErr)
        {
            stdErr = "";
            string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hsp_lsw_" + Guid.NewGuid().ToString("N") + ".ps1");
            try
            {
                string wrapped = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\r\n" + script;
                File.WriteAllText(tmp, wrapped, new UTF8Encoding(false));
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + tmp + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    StandardErrorEncoding = Encoding.UTF8,
                    StandardOutputEncoding = Encoding.UTF8,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var proc = Process.Start(psi))
                {
                    string err = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(timeoutMs);
                    stdErr = (err ?? "").Trim();
                    return proc.HasExited ? proc.ExitCode : -1;
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        public static bool InstallOrUpdate(UpdateCheckResult releaseInfo, bool onlyIfChanged, Action<string> onProgress)
        {
            if (!IsDeveloperModeEnabled())
                throw new Exception("Включите «Режим разработчика» в Параметрах Windows");

            AppUpdater.EnsureTls12();
            var info = releaseInfo;
            if (info == null || string.IsNullOrEmpty(info.TagName))
                info = AppUpdater.CheckLatest();
            if (info == null || !info.Success || string.IsNullOrEmpty(info.TagName))
                throw new Exception("Не удалось получить данные о последнем релизе GitHub");

            string escTag = Uri.EscapeDataString(info.TagName);
            string zipUrl = "https://github.com/" + AppUpdater.GitHubRepo + "/releases/download/" + escTag + "/" + ZipAssetFileName;
            string shaUrl = "https://github.com/" + AppUpdater.GitHubRepo + "/releases/download/" + escTag + "/" + AppUpdater.ChecksumFileName;

            if (!AppUpdater.IsAllowedGitHubUrl(zipUrl))
                throw new Exception("Недопустимый URL загрузки");

            if (!AppUpdater.CheckAssetExists(zipUrl))
            {
                if (onlyIfChanged) return false;
                throw new Exception("В релизе " + info.TagName + " отсутствует " + ZipAssetFileName);
            }

            string expectedSha = null;
            try { expectedSha = AppUpdater.FetchExpectedSha256(shaUrl, ZipAssetFileName); } catch { }

            if (onlyIfChanged && !string.IsNullOrEmpty(expectedSha))
            {
                string installedSha = GetInstalledSha256();
                if (!string.IsNullOrEmpty(installedSha) &&
                    installedSha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    return false; // Lock screen widget unchanged in this release
                }
            }

            if (onProgress != null) onProgress("Скачивание виджета экрана блокировки (" + info.TagName + ")...");

            string installDir = GetInstallDir();
            string parentDir = System.IO.Path.GetDirectoryName(installDir);
            string zipTmp = System.IO.Path.Combine(parentDir, "_LockScreenWidget_download.zip");
            try { if (File.Exists(zipTmp)) File.Delete(zipTmp); } catch { }

            try
            {
                var req = AppUpdater.CreateNoCacheRequest(zipUrl, "GET", 120000);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var fs = new FileStream(zipTmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.CopyTo(fs);
                }

                var fi = new FileInfo(zipTmp);
                if (!fi.Exists || fi.Length < 65536)
                    throw new Exception("Загруженный архив повреждён");

                string actualSha = AppUpdater.ComputeSha256(zipTmp);
                if (!string.IsNullOrEmpty(expectedSha) &&
                    !actualSha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception("Контрольная сумма SHA-256 архива не совпала");
                }

                if (onProgress != null) onProgress("Распаковка и регистрация мини-приложения в Windows...");

                string ps =
                    "$ErrorActionPreference = 'Stop'\r\n" +
                    "$dir = '" + installDir.Replace("'", "''") + "'\r\n" +
                    "$zip = '" + zipTmp.Replace("'", "''") + "'\r\n" +
                    "$sha = '" + actualSha + "'\r\n" +
                    "Stop-Process -Name 'HomeStartPanelWidget' -Force -ErrorAction SilentlyContinue\r\n" +
                    "Start-Sleep -Milliseconds 350\r\n" +
                    "New-Item -ItemType Directory -Force -Path $dir | Out-Null\r\n" +
                    "Expand-Archive -LiteralPath $zip -DestinationPath $dir -Force\r\n" +
                    "Set-Content -Path (Join-Path $dir 'installed_sha256.txt') -Value $sha -Encoding Ascii\r\n" +
                    "$manifest = Join-Path $dir 'AppxManifest.xml'\r\n" +
                    "$ex = Get-AppxPackage -Name '" + PackageName + "' -ErrorAction SilentlyContinue\r\n" +
                    "if ($ex) { Add-AppxPackage -Register $manifest -ForceApplicationShutdown } else { Add-AppxPackage -Register $manifest }\r\n" +
                    "Stop-Process -Name 'WidgetService','WidgetBoard' -Force -ErrorAction SilentlyContinue\r\n";

                string err;
                int code = RunHiddenPowerShell(ps, 90000, out err);
                if (code != 0)
                    throw new Exception(string.IsNullOrEmpty(err) ? ("Ошибка регистрации (код " + code + ")") : err);

                return true;
            }
            finally
            {
                try { if (File.Exists(zipTmp)) File.Delete(zipTmp); } catch { }
            }
        }

        public static void Uninstall()
        {
            string installDir = GetInstallDir();
            string ps =
                "$ErrorActionPreference = 'SilentlyContinue'\r\n" +
                "Stop-Process -Name 'HomeStartPanelWidget' -Force\r\n" +
                "Start-Sleep -Milliseconds 350\r\n" +
                "$ex = Get-AppxPackage -Name '" + PackageName + "'\r\n" +
                "if ($ex) { Remove-AppxPackage -Package $ex.PackageFullName }\r\n" +
                "Stop-Process -Name 'WidgetService','WidgetBoard' -Force\r\n" +
                "Start-Sleep -Milliseconds 300\r\n" +
                "if (Test-Path '" + installDir.Replace("'", "''") + "') { Remove-Item -Recurse -Force '" + installDir.Replace("'", "''") + "' }\r\n";
            string err;
            RunHiddenPowerShell(ps, 30000, out err);
        }
    }
    public enum AuthState
    {
        Ok,
        MissingToken,
        InvalidToken
    }

    public class PanelConfig
    {
        public string RouterUrl = "http://192.168.1.1";
        public string Token = "";
        public int PollSeconds = 10;
        public string Theme = "system";
        public bool CenterStart = true;
        public int UpdateCheckMinutes = 180;
        public bool NotifyEnabled = true;
        public bool NotifyGrid = true;
        public bool NotifyBattery = true;
        public bool NotifyStationStuck = true;
        public bool NotifyInternet = true;
        public bool NotifyUpdates = true;

        public static readonly int[] AllowedUpdateCheckMinutes = new[] { 0, 30, 60, 180, 360, 720, 1440 };

        public static int NormalizeUpdateCheckMinutes(int mins)
        {
            if (mins < 0) return 180;
            for (int i = 0; i < AllowedUpdateCheckMinutes.Length; i++)
                if (AllowedUpdateCheckMinutes[i] == mins) return mins;
            return 180;
        }

        public static string GetUpdateIntervalLabel(int mins)
        {
            switch (NormalizeUpdateCheckMinutes(mins))
            {
                case 0: return "Вручную";
                case 30: return "Каждые 30 мин";
                case 60: return "Каждый час";
                case 180: return "Каждые 3 часа";
                case 360: return "Каждые 6 часов";
                case 720: return "Каждые 12 часов";
                case 1440: return "Раз в день";
                default: return "Каждые 3 часа";
            }
        }

        // Cached display labels synced automatically from router API ("meta")
        public string HomeName = "Умный дом";
        public string StationName = "АКБ";
        public string Isp1Name = "WAN 1";
        public string Isp2Name = "WAN 2";
        public string LteName = "LTE";

        public string GetBaseUrl()
        {
            string u = (RouterUrl ?? "").Trim();
            if (string.IsNullOrEmpty(u)) u = "http://192.168.1.1";
            if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                u = "http://" + u;
            return u.TrimEnd('/');
        }

        public string GetApiUrl()
        {
            return GetBaseUrl() + "/cgi-bin/api?action=panel_summary";
        }

        public string GetDashboardUrl()
        {
            return GetBaseUrl() + "/control.html";
        }

        public string GetAdminDashboardUrl()
        {
            return GetBaseUrl() + "/cgi-bin/luci/admin/network/network_core";
        }
    }

    public class EventItem
    {
        public string Time;
        public string Text;
        public string ColorHex;
    }

    public class TimelineSegment
    {
        public int FromSec;
        public int ToSec;
        public string State;
    }

    public class DashboardData
    {
        public bool IsDemo = false;
        public AuthState Auth = AuthState.Ok;
        public bool RouterOnline = false;
        public bool PowerOnline = false;
        public string HomeName = "Умный дом";
        public string StationName = "АКБ";
        public string Isp1Name = "WAN 1";
        public string Isp2Name = "WAN 2";
        public string LteName = "LTE";
        public string UpdatedAt = "";
        public string ErrorNote = "";
        public string Uptime = "";
        public bool GridOn = true;
        public int GridV = 0;
        public string GridSubtitle = "";
        public int Soc = 0;
        public bool BatCharging = false;
        public bool PowerStuck = false;
        public int GridW = 0;
        public int InvW = 0;
        public string PowerSubtitle = "";
        public string ActiveIspKey = "";
        public string WanName = "-";
        public string WanColorHex = "#A1A1AA";
        public string WanDetail = "";
        public bool WanOnline = false;
        public bool WwanOnline = false;
        public bool HasTodayStats = false;
        public double TodayUptimePct = 100.0;
        public int TodayMinSoc = 0;
        public int TodayOutages = 0;
        public int TodayGridOffSec = 0;
        public int DayNowSec = 0;
        public List<TimelineSegment> GridSegments = new List<TimelineSegment>();
        public List<TimelineSegment> NetSegments = new List<TimelineSegment>();
        public double PctIsp1 = 0.0;
        public double PctIsp2 = 0.0;
        public double PctLte = 0.0;
        public double PctDown = 100.0;
        public List<EventItem> Events = new List<EventItem>();
    }

    static class Native
    {
        public struct RECT { public int Left, Top, Right, Bottom; }

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        public const int DWMWA_CLOAKED = 14;
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_BORDER_COLOR = 34;
        public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        public const int DWMWCP_ROUND = 2;
        public const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic
        public const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);
        public const int WM_NCACTIVATE = 0x0086;
        public const int WM_SETTINGCHANGE = 0x001A;
        public const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS
        {
            public int Left, Right, Top, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X, Y;
        }

        public const uint MONITOR_DEFAULTTONEAREST = 2;
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        public static bool TryGetDpiScaleForPoint(int x, int y, out double sx, out double sy)
        {
            sx = 1.0; sy = 1.0;
            try
            {
                IntPtr hmon = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
                if (hmon != IntPtr.Zero)
                {
                    uint dx, dy;
                    if (GetDpiForMonitor(hmon, 0, out dx, out dy) == 0 && dx >= 96 && dy >= 96)
                    {
                        sx = dx / 96.0;
                        sy = dy / 96.0;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr DefWindowProc(IntPtr hWnd, int uMsg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr hObject);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        public static string GetProcessNameSafe(uint pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(512);
                    int sz = sb.Capacity;
                    if (QueryFullProcessImageName(h, 0, sb, ref sz))
                        return System.IO.Path.GetFileNameWithoutExtension(sb.ToString());
                }
                finally { CloseHandle(h); }
            }
            try { return Process.GetProcessById((int)pid).ProcessName; }
            catch { return ""; }
        }

        [DllImport("dwmapi.dll")] public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

        public static void ApplyWin11AcrylicGlass(IntPtr hwnd, bool isLight, bool forceAlwaysActive, int customBorderCol = DWMWA_COLOR_DEFAULT)
        {
            if (hwnd == IntPtr.Zero) return;

            var src = HwndSource.FromHwnd(hwnd);
            if (src != null)
            {
                if (src.CompositionTarget != null)
                    src.CompositionTarget.BackgroundColor = Colors.Transparent;

                if (forceAlwaysActive)
                {
                    src.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                    {
                        if (msg == WM_NCACTIVATE)
                        {
                            handled = true;
                            return DefWindowProc(h, WM_NCACTIVATE, new IntPtr(1), new IntPtr(-1));
                        }
                        return IntPtr.Zero;
                    });
                }
            }

            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, 4);

            int backdrop = DWMSBT_TRANSIENTWINDOW;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, 4);

            UpdateWin11GlassTheme(hwnd, isLight, customBorderCol);

            if (forceAlwaysActive)
            {
                SendMessage(hwnd, WM_NCACTIVATE, new IntPtr(1), IntPtr.Zero);
            }
        }

        public static void UpdateWin11GlassTheme(IntPtr hwnd, bool isLight, int customBorderCol = DWMWA_COLOR_DEFAULT)
        {
            if (hwnd == IntPtr.Zero) return;
            int dark = isLight ? 0 : 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);

            int borderCol = customBorderCol;
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderCol, 4);
        }

        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const int SW_RESTORE = 9;
        public const byte VK_ESCAPE = 0x1B;
        public const uint KEYEVENTF_KEYUP = 0x0002;

        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr hObject);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);

        public static bool IsStartMenuForeground()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(fg, out pid);
            if (pid == 0) return false;
            string pname = GetProcessNameSafe(pid);
            return pname.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase)
                || pname.Equals("SearchHost", StringComparison.OrdinalIgnoreCase);
        }

        public const byte VK_MENU = 0x12;
        public const int SW_SHOW = 5;
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int dwProcessId);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);

        public static bool DismissStartMenuIfOpen()
        {
            if (!IsStartMenuForeground()) return false;
            keybd_event(VK_ESCAPE, 0, 0, UIntPtr.Zero);
            keybd_event(VK_ESCAPE, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            return true;
        }

        public static void ForceForegroundWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            IntPtr fg = GetForegroundWindow();
            if (fg == hwnd) return;
            uint fgPid;
            uint fgThread = (fg != IntPtr.Zero) ? GetWindowThreadProcessId(fg, out fgPid) : 0;
            uint curThread = GetCurrentThreadId();
            bool attached = false;
            try
            {
                AllowSetForegroundWindow(-1);
                if (fgThread != 0 && fgThread != curThread)
                    attached = AttachThreadInput(curThread, fgThread, true);

                ShowWindow(hwnd, IsIconic(hwnd) ? SW_RESTORE : SW_SHOW);
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);

                if (GetForegroundWindow() != hwnd)
                {
                    keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
                    keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                    SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                    BringWindowToTop(hwnd);
                    SetForegroundWindow(hwnd);
                }
            }
            catch { }
            finally
            {
                if (attached) AttachThreadInput(curThread, fgThread, false);
            }
        }

        public static ImageSource CreateAppWindowIcon()
        {
            try
            {
                int size = 64;
                using (var bmp = new System.Drawing.Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.Clear(System.Drawing.Color.Transparent);

                    float s = size;
                    float pad = s * 0.06f;
                    float w = s - 2f * pad;
                    float r = w * 0.26f;
                    float d = r * 2f;

                    using (var path = new System.Drawing.Drawing2D.GraphicsPath())
                    {
                        path.AddArc(pad, pad, d, d, 180, 90);
                        path.AddArc(pad + w - d, pad, d, d, 270, 90);
                        path.AddArc(pad + w - d, pad + w - d, d, d, 0, 90);
                        path.AddArc(pad, pad + w - d, d, d, 90, 90);
                        path.CloseFigure();

                        using (var bgBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                            new System.Drawing.RectangleF(pad, pad, w, w),
                            System.Drawing.Color.FromArgb(255, 34, 34, 40),
                            System.Drawing.Color.FromArgb(255, 20, 20, 24), 90f))
                        {
                            g.FillPath(bgBrush, path);
                        }
                        using (var borderPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(215, 52, 211, 153), 2.8f))
                        {
                            g.DrawPath(borderPen, path);
                        }
                    }

                    using (var housePen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(250, 244, 244, 246), 4.5f))
                    {
                        housePen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                        housePen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                        housePen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                        g.DrawLines(housePen, new[]
                        {
                            new System.Drawing.PointF(s * 0.24f, s * 0.49f),
                            new System.Drawing.PointF(s * 0.50f, s * 0.24f),
                            new System.Drawing.PointF(s * 0.76f, s * 0.49f)
                        });
                        g.DrawLines(housePen, new[]
                        {
                            new System.Drawing.PointF(s * 0.32f, s * 0.44f),
                            new System.Drawing.PointF(s * 0.32f, s * 0.73f),
                            new System.Drawing.PointF(s * 0.68f, s * 0.73f),
                            new System.Drawing.PointF(s * 0.68f, s * 0.44f)
                        });
                    }

                    float dotR = s * 0.115f;
                    using (var dotBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 52, 211, 153)))
                    {
                        g.FillEllipse(dotBrush, s * 0.50f - dotR, s * 0.57f - dotR, dotR * 2f, dotR * 2f);
                    }

                    IntPtr hBmp = bmp.GetHbitmap();
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHBitmap(
                            hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    }
                    finally { DeleteObject(hBmp); }
                }
            }
            catch { return null; }
        }

        [ComImport, Guid("2246EA2D-CAEA-4444-A3C4-6DE827E44313"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAppVisibility
        {
            int GetAppVisibilityOnMonitor(IntPtr hMonitor, out int pMode);
            int IsLauncherVisible([MarshalAs(UnmanagedType.Bool)] out bool pfVisible);
            int Advise(IntPtr pCallback, out uint pdwCookie);
            int Unadvise(uint dwCookie);
        }

        [ComImport, Guid("7E5FE3D9-985F-4908-91F9-EE19F9FD1514")]
        public class AppVisibility { }
    }

    public class ThemePresetInfo
    {
        public string Id;
        public string Name;
        public string Description;

        public ThemePresetInfo(string id, string name, string desc)
        {
            Id = id;
            Name = name;
            Description = desc;
        }
    }

    public class ThemePalette
    {
        public string Id;
        public string Name;
        public bool IsLight;

        public string PanelGlassBg;
        public string SettingsGlassBg;
        public string TrayGlassBg;
        public int DwmBorderColor;

        public string FooterBg;
        public string FooterBorder;
        public string FooterHover;

        public string CardBg;
        public string CardHover;
        public string CardBorder;

        public string CtrlBg;
        public string CtrlHover;
        public string CtrlBorder;

        public string InputBg;
        public string InputFocusBg;
        public string InputBorder;
        public string InputLineIdle;

        public string TrackBg;
        public string BadgeBg;
        public string BadgeStroke;
        public string SeparatorBg;
        public string DropdownBg;
        public string DropdownBorder;

        public string FgMain;
        public string FgSecondary;
        public string FgMuted;
        public string FgIcon;

        public string AccentHex;
        public string AccentHoverHex;
        public string AccentSoftBgHex;
        public string AccentOnFillHex;

        public string SwatchSurfaceHex;
        public string SwatchAccentHex;

        public string SemGreen;
        public string SemAmber;
        public string SemRed;
    }

    public static class ThemeManager
    {
        public static readonly ThemePresetInfo[] Presets = new[]
        {
            new ThemePresetInfo("system",   "Системная (Windows)",  "Тема и контрастный цвет Windows"),
            new ThemePresetInfo("emerald",  "Изумрудный графит",    "Тёмное стекло · изумрудный акцент"),
            new ThemePresetInfo("midnight", "Полуночный океан",     "Глубокий синий · голубой акцент"),
            new ThemePresetInfo("violet",   "Неоновый аметист",     "Тёмный индиго · фиолетовый акцент"),
            new ThemePresetInfo("rose",     "Розовый бархат",       "Тёмно-вишнёвое стекло · розовый акцент"),
            new ThemePresetInfo("amber",    "Тёплый янтарь",        "Тёмный эспрессо · янтарный акцент"),
            new ThemePresetInfo("frost",    "Светлый хрусталь",     "Светлое стекло · сапфировый акцент"),
            new ThemePresetInfo("sage",     "Светлый шалфей",       "Светло-мятное стекло · лесной акцент"),
            new ThemePresetInfo("sakura",   "Светлая сакура",       "Нежно-розовое стекло · малиновый акцент")
        };

        public static string NormalizeId(string id)
        {
            string s = (id ?? "").Trim().ToLowerInvariant();
            foreach (var p in Presets)
                if (p.Id == s) return s;
            return "system";
        }

        public static string GetDisplayName(string id)
        {
            string norm = NormalizeId(id);
            foreach (var p in Presets)
                if (p.Id == norm) return p.Name;
            return Presets[0].Name;
        }

        public static bool ReadSystemLightTheme(bool forShell)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object v = forShell
                            ? (key.GetValue("SystemUsesLightTheme") ?? key.GetValue("AppsUseLightTheme"))
                            : (key.GetValue("AppsUseLightTheme") ?? key.GetValue("SystemUsesLightTheme"));
                        if (v is int) return ((int)v) != 0;
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool ReadSystemColorPrevalence()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("ColorPrevalence");
                        if (v is int) return ((int)v) != 0;
                    }
                }
            }
            catch { }
            return false;
        }

        private static void ReadWindowsAccentShades(out Color light2, out Color light1, out Color baseCol, out Color dark1, out Color dark2)
        {
            // Defaults: Windows 11 default blue (#0078D4)
            light2  = Color.FromRgb(0x4C, 0xC2, 0xFF);
            light1  = Color.FromRgb(0x00, 0x91, 0xF8);
            baseCol = Color.FromRgb(0x00, 0x78, 0xD4);
            dark1   = Color.FromRgb(0x00, 0x67, 0xC0);
            dark2   = Color.FromRgb(0x00, 0x3E, 0x92);

            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", false))
                {
                    if (key != null)
                    {
                        byte[] pal = key.GetValue("AccentPalette") as byte[];
                        if (pal != null && pal.Length >= 24)
                        {
                            // Palette layout: [0]=Light3, [1]=Light2, [2]=Light1, [3]=Base, [4]=Dark1, [5]=Dark2
                            light2  = Color.FromRgb(pal[4],  pal[5],  pal[6]);
                            light1  = Color.FromRgb(pal[8],  pal[9],  pal[10]);
                            baseCol = Color.FromRgb(pal[12], pal[13], pal[14]);
                            dark1   = Color.FromRgb(pal[16], pal[17], pal[18]);
                            dark2   = Color.FromRgb(pal[20], pal[21], pal[22]);
                            return;
                        }
                    }
                }
            }
            catch { }

            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AccentColor");
                        if (v is int)
                        {
                            uint u = (uint)(int)v; // 0xAABBGGRR
                            byte r = (byte)(u & 0xFF);
                            byte g = (byte)((u >> 8) & 0xFF);
                            byte b = (byte)((u >> 16) & 0xFF);
                            baseCol = Color.FromRgb(r, g, b);
                            light2 = Blend(baseCol, Colors.White, 0.32);
                            light1 = Blend(baseCol, Colors.White, 0.16);
                            dark1  = Blend(baseCol, Colors.Black, 0.16);
                            dark2  = Blend(baseCol, Colors.Black, 0.36);
                        }
                    }
                }
            }
            catch { }
        }

        private static Color Blend(Color a, Color b, double t)
        {
            byte r = (byte)Math.Round(a.R + (b.R - a.R) * t);
            byte g = (byte)Math.Round(a.G + (b.G - a.G) * t);
            byte bl = (byte)Math.Round(a.B + (b.B - a.B) * t);
            return Color.FromRgb(r, g, bl);
        }

        private static string HexRgb(Color c)
        {
            return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
        }

        private static string HexArgb(byte a, Color c)
        {
            return string.Format("#{0:X2}{1:X2}{2:X2}{3:X2}", a, c.R, c.G, c.B);
        }

        private static int ColorRef(Color c)
        {
            return (c.B << 16) | (c.G << 8) | c.R;
        }

        private static string ContrastTextOn(Color c)
        {
            double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
            return lum > 0.54 ? "#101012" : "#FFFFFF";
        }

        private static ThemePalette MakeBase(bool isLight)
        {
            if (!isLight)
            {
                return new ThemePalette
                {
                    IsLight = false,
                    PanelGlassBg = "#BA171719",
                    SettingsGlassBg = "#A017171A",
                    TrayGlassBg = "#B218181A",
                    DwmBorderColor = Native.DWMWA_COLOR_DEFAULT,

                    FooterBg = "#21000000",
                    FooterBorder = "#3A000000",
                    FooterHover = "#12FFFFFF",

                    CardBg = "#0CFFFFFF",
                    CardHover = "#17FFFFFF",
                    CardBorder = "#10FFFFFF",

                    CtrlBg = "#11FFFFFF",
                    CtrlHover = "#1AFFFFFF",
                    CtrlBorder = "#19FFFFFF",

                    InputBg = "#12FFFFFF",
                    InputFocusBg = "#26101014",
                    InputBorder = "#1AFFFFFF",
                    InputLineIdle = "#38FFFFFF",

                    TrackBg = "#22FFFFFF",
                    BadgeBg = "#FF18181B",
                    BadgeStroke = "#F4F4F6",
                    SeparatorBg = "#1AFFFFFF",
                    DropdownBg = "#F21E1E22",
                    DropdownBorder = "#28FFFFFF",

                    FgMain = "#F4F4F6",
                    FgSecondary = "#E4E4E7",
                    FgMuted = "#8E8E96",
                    FgIcon = "#E8E8EC",

                    SemGreen = "#34D399",
                    SemAmber = "#FBBF24",
                    SemRed = "#F87171"
                };
            }

            return new ThemePalette
            {
                IsLight = true,
                PanelGlassBg = "#C6F3F4F8",
                SettingsGlassBg = "#8AF7F8FB",
                TrayGlassBg = "#94F8F8FA",
                DwmBorderColor = Native.DWMWA_COLOR_DEFAULT,

                FooterBg = "#10000000",
                FooterBorder = "#1A000000",
                FooterHover = "#0F000000",

                CardBg = "#8CFFFFFF",
                CardHover = "#C4FFFFFF",
                CardBorder = "#16000000",

                CtrlBg = "#CCFFFFFF",
                CtrlHover = "#EEFFFFFF",
                CtrlBorder = "#1F000000",

                InputBg = "#D8FFFFFF",
                InputFocusBg = "#FFFFFFFF",
                InputBorder = "#22000000",
                InputLineIdle = "#44000000",

                TrackBg = "#1A000000",
                BadgeBg = "#F2FFFFFF",
                BadgeStroke = "#222228",
                SeparatorBg = "#16000000",
                DropdownBg = "#F6FAFAFC",
                DropdownBorder = "#22000000",

                FgMain = "#18181B",
                FgSecondary = "#32323A",
                FgMuted = "#64646E",
                FgIcon = "#28282E",

                SemGreen = "#15803D",
                SemAmber = "#B45309",
                SemRed = "#DC2626"
            };
        }

        private static void ApplyAccent(ThemePalette t, Color accent, Color hover, string swatchSurfaceHex)
        {
            t.AccentHex = HexRgb(accent);
            t.AccentHoverHex = HexRgb(hover);
            t.AccentSoftBgHex = HexArgb(t.IsLight ? (byte)0x1A : (byte)0x22, accent);
            t.AccentOnFillHex = ContrastTextOn(accent);
            t.SwatchSurfaceHex = swatchSurfaceHex;
            t.SwatchAccentHex = t.AccentHex;
        }

        public static ThemePalette Resolve(string themeId, bool forShell)
        {
            string id = NormalizeId(themeId);

            if (id == "system")
            {
                bool isLight = ReadSystemLightTheme(forShell);
                bool colorPrev = ReadSystemColorPrevalence();
                Color l2, l1, baseCol, d1, d2;
                ReadWindowsAccentShades(out l2, out l1, out baseCol, out d1, out d2);

                var t = MakeBase(isLight);
                t.Id = "system";
                t.Name = "Системная (Windows)";

                Color primary = isLight ? d1 : l2;
                Color hover = isLight ? d2 : l1;
                string surfHex = isLight ? "#ECEEF4" : "#222226";

                // If user enabled "Show accent color on Start and taskbar" in Windows, gently tint shell glass
                if (colorPrev)
                {
                    Color tint = isLight ? Blend(Color.FromRgb(0xF4, 0xF5, 0xF8), l2, 0.20) : Blend(Color.FromRgb(0x16, 0x16, 0x19), d2, 0.42);
                    t.PanelGlassBg = HexArgb(isLight ? (byte)0xC6 : (byte)0xBA, tint);
                    t.SettingsGlassBg = HexArgb(isLight ? (byte)0x8A : (byte)0xA2, tint);
                    t.TrayGlassBg = HexArgb(isLight ? (byte)0x94 : (byte)0xB4, tint);
                    surfHex = HexRgb(tint);
                }

                ApplyAccent(t, primary, hover, surfHex);
                return t;
            }

            if (id == "midnight")
            {
                var t = MakeBase(false);
                t.Id = id;
                t.Name = "Полуночный океан";
                t.PanelGlassBg = "#BA0D1524";
                t.SettingsGlassBg = "#A20E1729";
                t.TrayGlassBg = "#B610192B";
                t.BadgeBg = "#FF111C30";
                t.DropdownBg = "#F4121D32";
                ApplyAccent(t, Color.FromRgb(0x38, 0xBD, 0xF8), Color.FromRgb(0x0E, 0xA5, 0xE9), "#12203A");
                return t;
            }

            if (id == "violet")
            {
                var t = MakeBase(false);
                t.Id = id;
                t.Name = "Неоновый аметист";
                t.PanelGlassBg = "#BA161124";
                t.SettingsGlassBg = "#A2181228";
                t.TrayGlassBg = "#B61A142B";
                t.BadgeBg = "#FF1C162E";
                t.DropdownBg = "#F41E1730";
                ApplyAccent(t, Color.FromRgb(0xA7, 0x8B, 0xFA), Color.FromRgb(0x8B, 0x5C, 0xF6), "#231A38");
                return t;
            }

            if (id == "rose")
            {
                var t = MakeBase(false);
                t.Id = id;
                t.Name = "Розовый бархат";
                t.PanelGlassBg = "#BA21121B";
                t.SettingsGlassBg = "#A224141E";
                t.TrayGlassBg = "#B6261520";
                t.BadgeBg = "#FF2A1622";
                t.DropdownBg = "#F4291722";
                ApplyAccent(t, Color.FromRgb(0xF4, 0x72, 0xB6), Color.FromRgb(0xEC, 0x48, 0x99), "#321A28");
                return t;
            }

            if (id == "amber")
            {
                var t = MakeBase(false);
                t.Id = id;
                t.Name = "Тёплый янтарь";
                t.PanelGlassBg = "#BA1C1612";
                t.SettingsGlassBg = "#A21E1814";
                t.TrayGlassBg = "#B6201A15";
                t.BadgeBg = "#FF241C16";
                t.DropdownBg = "#F4251D17";
                ApplyAccent(t, Color.FromRgb(0xFB, 0xBF, 0x24), Color.FromRgb(0xF5, 0x9E, 0x0B), "#2C221A");
                return t;
            }

            if (id == "frost")
            {
                var t = MakeBase(true);
                t.Id = id;
                t.Name = "Светлый хрусталь";
                t.PanelGlassBg = "#C8F2F5FA";
                t.SettingsGlassBg = "#8CF5F7FC";
                t.TrayGlassBg = "#98F6F8FC";
                ApplyAccent(t, Color.FromRgb(0x00, 0x67, 0xC0), Color.FromRgb(0x00, 0x5A, 0x9E), "#EBF0F8");
                return t;
            }

            if (id == "sage")
            {
                var t = MakeBase(true);
                t.Id = id;
                t.Name = "Светлый шалфей";
                t.PanelGlassBg = "#C6EDF5F1";
                t.SettingsGlassBg = "#8AF0F7F3";
                t.TrayGlassBg = "#96F1F8F4";
                ApplyAccent(t, Color.FromRgb(0x05, 0x96, 0x69), Color.FromRgb(0x04, 0x78, 0x57), "#E4F1EA");
                return t;
            }

            if (id == "sakura")
            {
                var t = MakeBase(true);
                t.Id = id;
                t.Name = "Светлая сакура";
                t.PanelGlassBg = "#C8FAF0F5";
                t.SettingsGlassBg = "#8CFBF2F7";
                t.TrayGlassBg = "#98FCF3F8";
                ApplyAccent(t, Color.FromRgb(0xDB, 0x27, 0x77), Color.FromRgb(0xBE, 0x18, 0x5D), "#F7E4EE");
                return t;
            }

            // "emerald" — classic signature dark graphite + emerald
            var em = MakeBase(false);
            em.Id = "emerald";
            em.Name = "Изумрудный графит";
            ApplyAccent(em, Color.FromRgb(0x34, 0xD3, 0x99), Color.FromRgb(0x10, 0xB9, 0x81), "#1E1F23");
            return em;
        }
    }

    public class TrayMenuWindow : Window
    {
        private readonly ThemePalette _theme;
        private bool _readyToClose = false;
        private bool _isClosing = false;

        public static bool IsSystemLightTheme()
        {
            return ThemeManager.ReadSystemLightTheme(true);
        }

        private static SolidColorBrush B(string hex)
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        }

        private void SafeClose()
        {
            if (_isClosing) return;
            _isClosing = true;
            try { Close(); } catch { }
        }

        public TrayMenuWindow(ThemePalette theme, bool autostartChecked, Action onTogglePanel, Action onOpenDash, Action onRefresh, Action onOpenSettings, Action<bool> onToggleAutostart, Action onExit)
        {
            _theme = theme ?? ThemeManager.Resolve("system", true);

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            var root = new Border
            {
                Background = B(_theme.TrayGlassBg),
                Padding = new Thickness(4, 5, 4, 5),
                MinWidth = 232
            };

            var stack = new StackPanel();
            stack.Children.Add(MakeItem("\uE8A1", "Показать панель", true, false, () => { SafeClose(); onTogglePanel(); }));
            stack.Children.Add(MakeItem("\uE774", "Открыть дашборд", false, false, () => { SafeClose(); onOpenDash(); }));
            stack.Children.Add(MakeItem("\uE72C", "Обновить данные", false, false, () => { SafeClose(); onRefresh(); }));
            stack.Children.Add(MakeSeparator());
            stack.Children.Add(MakeItem("\uE713", "Настройки...", false, false, () => { SafeClose(); onOpenSettings(); }));
            stack.Children.Add(MakeItem(autostartChecked ? "\uE73E" : "", "Автозапуск с Windows", false, autostartChecked, () => { SafeClose(); onToggleAutostart(!autostartChecked); }));
            stack.Children.Add(MakeSeparator());
            stack.Children.Add(MakeItem("\uE7E8", "Выход", false, false, () => { SafeClose(); onExit(); }));

            root.Child = stack;
            Content = root;

            SourceInitialized += (s, e) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
                Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW);
                Native.ApplyWin11AcrylicGlass(hwnd, _theme.IsLight, true, _theme.DwmBorderColor);
            };

            Deactivated += (s, e) => { if (_readyToClose) SafeClose(); };
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) SafeClose(); };
        }

        private Border MakeSeparator()
        {
            return new Border
            {
                Height = 1,
                Background = B(_theme.SeparatorBg),
                Margin = new Thickness(8, 4, 8, 4)
            };
        }

        private Border MakeItem(string glyph, string text, bool bold, bool accentGlyph, Action onClick)
        {
            var normalBg = Brushes.Transparent;
            var hoverBg = B(_theme.FooterHover);
            var fg = B(_theme.FgMain);
            var glyphFg = accentGlyph ? B(_theme.AccentHex) : B(_theme.FgSecondary);

            var row = new Border
            {
                Background = normalBg,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 7, 14, 7),
                Margin = new Thickness(1, 1, 1, 1),
                Cursor = Cursors.Hand
            };
            row.MouseEnter += (s, e) => row.Background = hoverBg;
            row.MouseLeave += (s, e) => row.Background = normalBg;
            row.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var ic = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = glyphFg,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var lbl = new TextBlock
            {
                Text = text,
                FontSize = 13,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center
            };

            Grid.SetColumn(ic, 0);
            Grid.SetColumn(lbl, 1);
            g.Children.Add(ic);
            g.Children.Add(lbl);
            row.Child = g;
            return row;
        }

        public void ShowAtCursor()
        {
            var pt = System.Windows.Forms.Cursor.Position;
            var screen = System.Windows.Forms.Screen.FromPoint(pt);

            _readyToClose = false;
            Opacity = 0;
            Left = -30000;
            Top = -30000;
            Show();
            UpdateLayout();

            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            double curX = pt.X / sx;
            double curY = pt.Y / sy;
            double monLeft = screen.Bounds.Left / sx;
            double monTop = screen.Bounds.Top / sy;
            double monRight = screen.Bounds.Right / sx;
            double monBottom = screen.Bounds.Bottom / sy;

            double w = ActualWidth > 0 ? ActualWidth : 240;
            double h = ActualHeight > 0 ? ActualHeight : 210;

            double x = curX;
            double y = curY - h - 6;

            if (x + w > monRight - 8) x = curX - w;
            if (x < monLeft + 8) x = monLeft + 8;
            if (y < monTop + 8) y = curY + 6;
            if (y + h > monBottom - 8) y = monBottom - h - 8;

            Left = x;
            Top = y;

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST,
                    (int)Math.Round(x * sx), (int)Math.Round(y * sy),
                    (int)Math.Round(w * sx), (int)Math.Round(h * sy),
                    Native.SWP_SHOWWINDOW);
                Native.SetForegroundWindow(hwnd);
            }

            Activate();
            Focus();
            BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(95))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });

            Dispatcher.BeginInvoke(new Action(() => { _readyToClose = true; }), DispatcherPriority.Input);
        }
    }

    public class SettingsWindow : Window
    {
        private readonly Action<PanelConfig> _onSaved;
        private readonly Action<string> _onOpenDash;
        private readonly Action<string> _onThemePreview;
        private readonly Action<UpdateCheckResult> _onUpdateChecked;
        private readonly Action _onBeforeUpdateRestart;
        private readonly string _originalThemeId;
        private readonly PanelConfig _baseConfig;

        private ThemePalette _theme;
        private string _selectedThemeId;
        private bool _centerStart;
        private int _updateCheckMinutes;
        private bool _notifyEnabled;
        private bool _notifyGrid;
        private bool _notifyBattery;
        private bool _notifyStationStuck;
        private bool _notifyInternet;
        private bool _notifyUpdates;
        private bool _saved = false;
        private UpdateCheckResult _updateInfo;
        private bool _updateBusy = false;
        private bool _lockWidgetBusy = false;

        private TextBox _tbUrl;
        private PasswordBox _pbToken;
        private TextBox _tbTokenPlain;
        private TextBlock _eyeGlyph;
        private TextBox _tbPoll;
        private Border _statusBar;
        private TextBlock _statusIcon;
        private TextBlock _lblTestStatus;
        private ScrollViewer _bodyScroll;
        private Popup _themePopup;
        private Popup _updateIntervalPopup;

        private bool _tokenVisible = false;
        private bool _syncingToken = false;
        private string _lastStatusMsg = "";
        private string _lastStatusSev = "info";

        private static SolidColorBrush B(string hex)
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        }

        public SettingsWindow(PanelConfig current, UpdateCheckResult initialUpdate, Action<PanelConfig> onSaved, Action<string> onOpenDash, Action<string> onThemePreview, Action<UpdateCheckResult> onUpdateChecked, Action onBeforeUpdateRestart)
        {
            _onSaved = onSaved;
            _onOpenDash = onOpenDash;
            _onThemePreview = onThemePreview;
            _onUpdateChecked = onUpdateChecked;
            _onBeforeUpdateRestart = onBeforeUpdateRestart;
            _updateInfo = initialUpdate;
            _baseConfig = current ?? new PanelConfig();
            _originalThemeId = ThemeManager.NormalizeId(_baseConfig.Theme);
            _selectedThemeId = _originalThemeId;
            _centerStart = _baseConfig.CenterStart;
            _updateCheckMinutes = PanelConfig.NormalizeUpdateCheckMinutes(_baseConfig.UpdateCheckMinutes);
            _notifyEnabled = _baseConfig.NotifyEnabled;
            _notifyGrid = _baseConfig.NotifyGrid;
            _notifyBattery = _baseConfig.NotifyBattery;
            _notifyStationStuck = _baseConfig.NotifyStationStuck;
            _notifyInternet = _baseConfig.NotifyInternet;
            _notifyUpdates = _baseConfig.NotifyUpdates;
            _theme = ThemeManager.Resolve(_selectedThemeId, false);

            Title = "Настройки — " + _baseConfig.HomeName;
            Width = 476;
            SizeToContent = SizeToContent.Height;
            MaxHeight = Math.Max(520, SystemParameters.WorkArea.Height - 60);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Topmost = false;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            var appIcon = Native.CreateAppWindowIcon();
            if (appIcon != null) Icon = appIcon;

            BuildContent(
                _baseConfig.GetBaseUrl(),
                _baseConfig.Token ?? "",
                _baseConfig.PollSeconds);

            SourceInitialized += (s, e) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                // forceAlwaysActive = true keeps real-time Win11 DWM Acrylic blur alive at all times
                Native.ApplyWin11AcrylicGlass(hwnd, _theme.IsLight, true, _theme.DwmBorderColor);

                var src = HwndSource.FromHwnd(hwnd);
                if (src != null)
                {
                    src.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                    {
                        if ((msg == Native.WM_SETTINGCHANGE || msg == Native.WM_DWMCOLORIZATIONCOLORCHANGED)
                            && _selectedThemeId == "system")
                        {
                            Dispatcher.BeginInvoke(new Action(() => RefreshThemeVisuals()));
                        }
                        return IntPtr.Zero;
                    });
                }
            };

            Closed += (s, e) =>
            {
                if (!_saved && _selectedThemeId != _originalThemeId && _onThemePreview != null)
                    _onThemePreview(_originalThemeId);
            };

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    if (_themePopup != null && _themePopup.IsOpen)
                    {
                        _themePopup.IsOpen = false;
                        e.Handled = true;
                    }
                    else if (_updateIntervalPopup != null && _updateIntervalPopup.IsOpen)
                    {
                        _updateIntervalPopup.IsOpen = false;
                        e.Handled = true;
                    }
                    else
                    {
                        Close();
                    }
                }
                else if (e.Key == Key.Enter)
                {
                    if ((_themePopup == null || !_themePopup.IsOpen) &&
                        (_updateIntervalPopup == null || !_updateIntervalPopup.IsOpen))
                        SaveAndClose();
                }
            };
        }

        private void SelectTheme(string themeId)
        {
            string norm = ThemeManager.NormalizeId(themeId);
            if (_themePopup != null) _themePopup.IsOpen = false;
            if (norm == _selectedThemeId) return;

            _selectedThemeId = norm;
            RefreshThemeVisuals();
            if (_onThemePreview != null)
                _onThemePreview(_selectedThemeId);
        }

        private void SelectUpdateInterval(int mins)
        {
            int norm = PanelConfig.NormalizeUpdateCheckMinutes(mins);
            if (_updateIntervalPopup != null) _updateIntervalPopup.IsOpen = false;
            if (norm == _updateCheckMinutes) return;

            _updateCheckMinutes = norm;
            RefreshThemeVisuals();
        }

        private void RefreshThemeVisuals()
        {
            string urlVal = _tbUrl != null ? _tbUrl.Text : _baseConfig.GetBaseUrl();
            string tokVal = GetTokenText();
            int pollVal = 10;
            if (_tbPoll != null) int.TryParse((_tbPoll.Text ?? "").Trim(), out pollVal);
            if (pollVal < 3) pollVal = 10;
            double scrollOff = _bodyScroll != null ? _bodyScroll.VerticalOffset : 0;

            _theme = ThemeManager.Resolve(_selectedThemeId, false);
            BuildContent(urlVal, tokVal, pollVal);

            if (_bodyScroll != null && scrollOff > 0)
                _bodyScroll.ScrollToVerticalOffset(scrollOff);

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                Native.UpdateWin11GlassTheme(hwnd, _theme.IsLight, _theme.DwmBorderColor);
        }

        private void BuildContent(string urlText, string tokenText, int pollSeconds)
        {
            if (_themePopup != null) _themePopup.IsOpen = false;
            _themePopup = null;
            if (_updateIntervalPopup != null) _updateIntervalPopup.IsOpen = false;
            _updateIntervalPopup = null;

            var t = _theme;
            var fgMain = B(t.FgMain);
            var fgMuted = B(t.FgMuted);
            var fgAccent = B(t.AccentHex);
            var appIcon = Icon;

            // Live Win11 Acrylic glassmorphism shell
            var root = new Border
            {
                Background = B(t.SettingsGlassBg)
            };

            var rootGrid = new Grid();
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Title bar
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Settings cards
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Native footer bar

            // === 1. NATIVE WIN11 DRAGGABLE TITLE BAR ===
            var titleBar = new Grid
            {
                Height = 46,
                Background = Brushes.Transparent
            };
            titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleBar.MouseLeftButtonDown += (s, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed)
                {
                    try { DragMove(); } catch { }
                }
            };

            var titleStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(18, 0, 0, 0)
            };
            if (appIcon != null)
            {
                var imgIcon = new Image
                {
                    Source = appIcon,
                    Width = 18,
                    Height = 18,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                };
                RenderOptions.SetBitmapScalingMode(imgIcon, BitmapScalingMode.HighQuality);
                titleStack.Children.Add(imgIcon);
            }
            titleStack.Children.Add(new TextBlock
            {
                Text = "Настройки",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = fgMain,
                VerticalAlignment = VerticalAlignment.Center
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = "·  " + _baseConfig.HomeName,
                FontSize = 12,
                Foreground = fgMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            });

            // Native Win11 caption close button (transparent -> red #C42B1C hover)
            var closeGlyph = new TextBlock
            {
                Text = "\uE8BB",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10,
                Foreground = fgMain,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var btnClose = new Border
            {
                Width = 46,
                Height = 34,
                Background = B("#00FFFFFF"),
                VerticalAlignment = VerticalAlignment.Top,
                Cursor = Cursors.Hand,
                ToolTip = "Закрыть (Esc)",
                Child = closeGlyph
            };
            var closeNormalBg = B("#00FFFFFF");
            var closeHoverBg = B("#C42B1C");
            btnClose.MouseEnter += (s, e) => { btnClose.Background = closeHoverBg; closeGlyph.Foreground = Brushes.White; };
            btnClose.MouseLeave += (s, e) => { btnClose.Background = closeNormalBg; closeGlyph.Foreground = fgMain; };
            btnClose.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            btnClose.MouseLeftButtonUp += (s, e) => { e.Handled = true; Close(); };

            Grid.SetColumn(titleStack, 0);
            Grid.SetColumn(btnClose, 1);
            titleBar.Children.Add(titleStack);
            titleBar.Children.Add(btnClose);
            Grid.SetRow(titleBar, 0);
            rootGrid.Children.Add(titleBar);

            // === 2. FLUENT SETTINGS CARDS BODY ===
            var body = new StackPanel
            {
                Margin = new Thickness(20, 4, 20, 18)
            };

            // Card 1: Theme selector (System + Curated Presets)
            var themeSelector = BuildThemeDropdown();
            string themeSub = (_selectedThemeId == "system")
                ? (t.IsLight ? "Светлая тема и акцент Windows" : "Тёмная тема и акцент Windows")
                : "Пресет оформления панели и окна";
            var themeHeader = MakeCardHeader("\uE790", "Тема оформления", themeSub, fgMain, fgMuted, fgAccent, themeSelector);
            body.Children.Add(MakeSettingsCard(themeHeader, t.CardBg, t.CardBorder, new Thickness(0, 0, 0, 10)));

            // Card 2: Router URL
            var urlCardBody = new StackPanel();
            urlCardBody.Children.Add(MakeCardHeader("\uE774", "Адрес роутера OpenWrt", "Локальный IP или домен панели", fgMain, fgMuted, fgAccent, null));
            Border urlShell;
            _tbUrl = MakeFluentTextBox(urlText, fgMain, t.AccentHex, out urlShell);
            urlShell.Margin = new Thickness(0, 10, 0, 0);
            urlCardBody.Children.Add(urlShell);
            body.Children.Add(MakeSettingsCard(urlCardBody, t.CardBg, t.CardBorder, new Thickness(0, 0, 0, 10)));

            // Card 3: Auth Token
            var tokCardBody = new StackPanel();
            var lnkDash = new Border
            {
                Background = B("#00FFFFFF"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 4, 8, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "Открыть веб-дашборд роутера для выпуска токена"
            };
            var lnkNormal = B("#00FFFFFF");
            var lnkHover = B(t.AccentSoftBgHex);
            lnkDash.MouseEnter += (s, e) => lnkDash.Background = lnkHover;
            lnkDash.MouseLeave += (s, e) => lnkDash.Background = lnkNormal;
            lnkDash.MouseLeftButtonUp += (s, e) => { e.Handled = true; _onOpenDash(_tbUrl.Text); };
            var lnkStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            lnkStack.Children.Add(new TextBlock
            {
                Text = "Выпустить",
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = fgAccent,
                VerticalAlignment = VerticalAlignment.Center
            });
            lnkStack.Children.Add(new TextBlock
            {
                Text = "\uE8A7",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10.5,
                Foreground = fgAccent,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 1, 0, 0)
            });
            lnkDash.Child = lnkStack;

            tokCardBody.Children.Add(MakeCardHeader("\uE8D7", "Токен доступа", "Выпускается в веб-дашборде («Токены»), только чтение", fgMain, fgMuted, fgAccent, lnkDash));

            var tokRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            tokRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tokRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tokRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _pbToken = new PasswordBox
            {
                Password = tokenText ?? "",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = fgMain,
                CaretBrush = fgMain,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center,
                Visibility = _tokenVisible ? Visibility.Collapsed : Visibility.Visible
            };
            _tbTokenPlain = new TextBox
            {
                Text = tokenText ?? "",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = fgMain,
                CaretBrush = fgMain,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 12,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                VerticalContentAlignment = VerticalAlignment.Center,
                Visibility = _tokenVisible ? Visibility.Visible : Visibility.Collapsed
            };

            _pbToken.PasswordChanged += (s, e) =>
            {
                if (_syncingToken) return;
                _syncingToken = true;
                _tbTokenPlain.Text = _pbToken.Password;
                _syncingToken = false;
            };
            _tbTokenPlain.TextChanged += (s, e) =>
            {
                if (_syncingToken) return;
                _syncingToken = true;
                _pbToken.Password = _tbTokenPlain.Text;
                _syncingToken = false;
            };

            var tokInputGrid = new Grid();
            tokInputGrid.Children.Add(_pbToken);
            tokInputGrid.Children.Add(_tbTokenPlain);
            var tokShell = WrapFluentInputShell(tokInputGrid, t.AccentHex, _pbToken, _tbTokenPlain);

            var btnEye = MakeFluentButton(_tokenVisible ? "\uED1A" : "\uE7B3", "", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, true, () => ToggleTokenVisibility(), out _eyeGlyph);
            btnEye.Width = 34;
            btnEye.Height = 34;
            btnEye.Margin = new Thickness(6, 0, 0, 0);
            btnEye.ToolTip = "Показать / скрыть токен";

            TextBlock pasteGlyphDummy;
            var btnPaste = MakeFluentButton("\uE77F", "Вставить", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, false, () =>
            {
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        string clip = Clipboard.GetText().Trim();
                        SetTokenText(clip);
                        SetStatus("Токен вставлен из буфера обмена", "info");
                    }
                }
                catch { }
            }, out pasteGlyphDummy);
            btnPaste.Height = 34;
            btnPaste.Margin = new Thickness(6, 0, 0, 0);

            Grid.SetColumn(tokShell, 0);
            Grid.SetColumn(btnEye, 1);
            Grid.SetColumn(btnPaste, 2);
            tokRow.Children.Add(tokShell);
            tokRow.Children.Add(btnEye);
            tokRow.Children.Add(btnPaste);
            tokCardBody.Children.Add(tokRow);
            body.Children.Add(MakeSettingsCard(tokCardBody, t.CardBg, t.CardBorder, new Thickness(0, 0, 0, 10)));

            // Card 4: Poll Interval (single-row Win11 SettingsCard with NumberBox stepper)
            var pollStepper = new Grid { VerticalAlignment = VerticalAlignment.Center };
            pollStepper.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pollStepper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            pollStepper.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock stepMinusDummy, stepPlusDummy;
            var btnMinus = MakeFluentButton("\uE738", "", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, true, () => StepPoll(-1), out stepMinusDummy);
            btnMinus.Width = 30;
            btnMinus.Height = 32;
            btnMinus.CornerRadius = new CornerRadius(5, 0, 0, 5);
            btnMinus.ToolTip = "Уменьшить интервал";

            _tbPoll = new TextBox
            {
                Text = pollSeconds.ToString(),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = fgMain,
                CaretBrush = fgMain,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(2, 0, 2, 0)
            };
            var pollShell = WrapFluentInputShell(_tbPoll, t.AccentHex, _tbPoll, null);
            pollShell.Height = 32;
            pollShell.CornerRadius = new CornerRadius(0);
            pollShell.BorderThickness = new Thickness(0, 1, 0, 1);

            var btnPlus = MakeFluentButton("\uE710", "", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, true, () => StepPoll(1), out stepPlusDummy);
            btnPlus.Width = 30;
            btnPlus.Height = 32;
            btnPlus.CornerRadius = new CornerRadius(0, 5, 5, 0);
            btnPlus.ToolTip = "Увеличить интервал";

            Grid.SetColumn(btnMinus, 0);
            Grid.SetColumn(pollShell, 1);
            Grid.SetColumn(btnPlus, 2);
            pollStepper.Children.Add(btnMinus);
            pollStepper.Children.Add(pollShell);
            pollStepper.Children.Add(btnPlus);

            var pollHeader = MakeCardHeader("\uE72C", "Интервал обновления", "Частота опроса роутера (3–300 сек)", fgMain, fgMuted, fgAccent, pollStepper);
            body.Children.Add(MakeSettingsCard(pollHeader, t.CardBg, t.CardBorder, new Thickness(0, 0, 0, 10)));

            // Card 5: Center Start Menu toggle (shifts Start Menu right so composite stays centered)
            var centerToggle = MakeFluentToggle(_centerStart, val => { _centerStart = val; });
            var centerHeader = MakeCardHeader("\uE8E3", "Центрировать меню «Пуск»", "Сдвигать «Пуск» вправо для центровки композиции", fgMain, fgMuted, fgAccent, centerToggle);
            body.Children.Add(MakeSettingsCard(centerHeader, t.CardBg, t.CardBorder, new Thickness(0, 0, 0, 10)));

            // Card 6: Windows Notifications (master toggle + per-category toggles)
            var notifyMasterToggle = MakeFluentToggle(_notifyEnabled, val =>
            {
                _notifyEnabled = val;
                RefreshThemeVisuals();
            });
            var notifyHeader = MakeCardHeader("\uEA8F", "Уведомления Windows", "Системные баннеры о событиях и обновлениях", fgMain, fgMuted, fgAccent, notifyMasterToggle);
            var notifyContent = new StackPanel();
            notifyContent.Children.Add(notifyHeader);

            if (_notifyEnabled)
            {
                notifyContent.Children.Add(new Border
                {
                    Height = 1,
                    Background = B(t.CardBorder),
                    Margin = new Thickness(0, 10, 0, 6)
                });
                notifyContent.Children.Add(MakeSubToggleRow("\uE945", "Сеть 220В", "Отключение и восстановление питания", _notifyGrid, val => { _notifyGrid = val; }, fgMain, fgMuted));
                notifyContent.Children.Add(MakeSubToggleRow("\uE83F", "Низкий заряд АКБ", "При разряде ниже 20% и 10%", _notifyBattery, val => { _notifyBattery = val; }, fgMain, fgMuted));
                notifyContent.Children.Add(MakeSubToggleRow("\uE7BA", "Зависание станции", "Фантомная нагрузка в Standby без заряда", _notifyStationStuck, val => { _notifyStationStuck = val; }, fgMain, fgMuted));
                notifyContent.Children.Add(MakeSubToggleRow("\uE774", "Канал интернета", "Смена провайдера или переход на LTE", _notifyInternet, val => { _notifyInternet = val; }, fgMain, fgMuted));
                notifyContent.Children.Add(MakeSubToggleRow("\uE895", "Обновления виджета", "Выход новой версии на GitHub", _notifyUpdates, val => { _notifyUpdates = val; }, fgMain, fgMuted));
            }
            body.Children.Add(MakeSettingsCard(notifyContent, t.CardBg, t.CardBorder, new Thickness(0, 0, 0, 10)));

            // Card 7: Lock Screen Widget companion
            bool lswInstalled = LockScreenWidgetManager.IsInstalled();
            bool devModeOn = LockScreenWidgetManager.IsDeveloperModeEnabled();
            string lswSub = _lockWidgetBusy
                ? "Выполняется операция..."
                : (lswInstalled
                    ? "Установлен · добавьте в Параметрах экрана блокировки"
                    : (devModeOn
                        ? "Сеть 220В, АКБ и интернет на экране блокировки"
                        : "Требуется Режим разработчика в Параметрах Windows"));

            UIElement lswRight;
            if (lswInstalled)
            {
                var lswBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                TextBlock dLsw1, dLsw2;
                var btnLswCfg = MakeFluentButton("\uE713", "Настроить", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, false, () => LockScreenWidgetManager.OpenLockScreenSettings(), out dLsw1);
                btnLswCfg.Height = 30;
                btnLswCfg.Margin = new Thickness(0, 0, 6, 0);
                btnLswCfg.ToolTip = "Открыть Параметры экрана блокировки Windows";
                var btnLswDel = MakeFluentButton("\uE74D", "", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, true, () => UninstallLockScreenWidget(), out dLsw2);
                btnLswDel.Width = 30;
                btnLswDel.Height = 30;
                btnLswDel.ToolTip = "Удалить мини-приложение экрана блокировки";
                lswBtns.Children.Add(btnLswCfg);
                lswBtns.Children.Add(btnLswDel);
                lswRight = lswBtns;
            }
            else if (!devModeOn)
            {
                var lswBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                TextBlock dDev1, dDev2;
                var btnDevOpen = MakeFluentButton("\uE8A7", "Включить", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, false, () => LockScreenWidgetManager.OpenDeveloperSettings(), out dDev1);
                btnDevOpen.Height = 30;
                btnDevOpen.Margin = new Thickness(0, 0, 6, 0);
                btnDevOpen.ToolTip = "Открыть «Для разработчиков» в Параметрах Windows";
                var btnDevRef = MakeFluentButton("\uE72C", "", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, true, () => RefreshThemeVisuals(), out dDev2);
                btnDevRef.Width = 30;
                btnDevRef.Height = 30;
                btnDevRef.ToolTip = "Проверить статус Режима разработчика";
                lswBtns.Children.Add(btnDevOpen);
                lswBtns.Children.Add(btnDevRef);
                lswRight = lswBtns;
            }
            else
            {
                TextBlock dLswInst;
                var btnLswInst = MakeFluentButton(
                    "\uE896",
                    _lockWidgetBusy ? "Установка..." : "Установить",
                    t.CtrlBg, t.CtrlHover, t.CtrlBorder,
                    fgMain, false,
                    () => InstallLockScreenWidget(),
                    out dLswInst);
                btnLswInst.Height = 32;
                lswRight = btnLswInst;
            }
            var lswHeader = MakeCardHeader("\uE72E", "Виджет экрана блокировки", lswSub, fgMain, fgMuted, fgAccent, lswRight);
            body.Children.Add(MakeSettingsCard(lswHeader, t.CardBg, t.CardBorder, new Thickness(0, 0, 0, 10)));

            // Card 8: App Update from GitHub Releases
            bool hasUpd = (_updateInfo != null && _updateInfo.HasUpdate);
            string updSub = _updateBusy
                ? "Загрузка и проверка..."
                : (hasUpd
                    ? string.Format("Текущая v{0} → доступна v{1}", AppUpdater.CurrentVersion, _updateInfo.LatestVersion)
                    : string.Format("Версия v{0} · GitHub Releases", AppUpdater.CurrentVersion));

            TextBlock updGlyphDummy;
            Border btnUpdate;
            if (hasUpd)
            {
                btnUpdate = MakeFluentButton(
                    "\uE896",
                    _updateBusy ? "Обновление..." : "Обновить",
                    t.AccentHex, t.AccentHoverHex,
                    t.IsLight ? "#22000000" : "#26FFFFFF",
                    B(t.AccentOnFillHex), false,
                    () => StartDownloadAndApplyUpdate(),
                    out updGlyphDummy);
            }
            else
            {
                btnUpdate = MakeFluentButton(
                    "\uE895",
                    _updateBusy ? "Проверка..." : "Проверить",
                    t.CtrlBg, t.CtrlHover, t.CtrlBorder,
                    fgMain, false,
                    () => CheckForUpdates(),
                    out updGlyphDummy);
            }
            btnUpdate.Height = 32;
            btnUpdate.ToolTip = "https://github.com/" + AppUpdater.GitHubRepo + "/releases";

            var updHeader = MakeCardHeader("\uE895", "Обновление приложения", updSub, fgMain, fgMuted, fgAccent, btnUpdate);
            var updContent = new StackPanel();
            updContent.Children.Add(updHeader);
            updContent.Children.Add(new Border
            {
                Height = 1,
                Background = B(t.CardBorder),
                Margin = new Thickness(0, 10, 0, 10)
            });

            var autoRow = new Grid();
            autoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            autoRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var autoLblStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            autoLblStack.Children.Add(new TextBlock
            {
                Text = "Автопроверка обновлений",
                FontSize = 12.5,
                FontWeight = FontWeights.Normal,
                Foreground = fgMain
            });
            autoLblStack.Children.Add(new TextBlock
            {
                Text = "Проверка новых релизов в фоне",
                FontSize = 11,
                Foreground = fgMuted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0)
            });

            var updIntervalDropdown = BuildUpdateIntervalDropdown();
            Grid.SetColumn(autoLblStack, 0);
            Grid.SetColumn(updIntervalDropdown, 1);
            autoRow.Children.Add(autoLblStack);
            autoRow.Children.Add(updIntervalDropdown);
            updContent.Children.Add(autoRow);

            body.Children.Add(MakeSettingsCard(updContent, t.CardBg, t.CardBorder, new Thickness(0)));

            // Fluent InfoBar (status feedback, hidden by default)
            _statusBar = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 10, 0, 0),
                Visibility = Visibility.Collapsed
            };
            var statusGrid = new Grid();
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _statusIcon = new TextBlock
            {
                Text = "\uE946",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 9, 0)
            };
            _lblTestStatus = new TextBlock
            {
                Text = "",
                FontSize = 12,
                Foreground = fgMain,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_statusIcon, 0);
            Grid.SetColumn(_lblTestStatus, 1);
            statusGrid.Children.Add(_statusIcon);
            statusGrid.Children.Add(_lblTestStatus);
            _statusBar.Child = statusGrid;
            body.Children.Add(_statusBar);

            if (!string.IsNullOrEmpty(_lastStatusMsg))
                SetStatus(_lastStatusMsg, _lastStatusSev);

            _bodyScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = body
            };
            _bodyScroll.Resources[typeof(ScrollBar)] = DashboardWindow.CreateFluentScrollBarStyle(t.IsLight);
            Grid.SetRow(_bodyScroll, 1);
            rootGrid.Children.Add(_bodyScroll);

            // === 3. FULL-BLEED NATIVE WIN11 FOOTER BAR ===
            var footerBar = new Border
            {
                Height = 62,
                Background = B(t.FooterBg),
                BorderBrush = B(t.FooterBorder),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(20, 0, 20, 0)
            };
            var btnRow = new Grid { VerticalAlignment = VerticalAlignment.Center };
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock d1, d2, d3;
            var btnTest = MakeFluentButton("\uE701", "Проверить", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, false, () => RunConnectionTest(), out d1);
            btnTest.Height = 34;

            var btnCancel = MakeFluentButton("", "Отмена", t.CtrlBg, t.CtrlHover, t.CtrlBorder, fgMain, false, () => Close(), out d2);
            btnCancel.Height = 34;
            btnCancel.MinWidth = 84;
            btnCancel.Margin = new Thickness(0, 0, 8, 0);

            var btnSave = MakeFluentButton("", "Сохранить",
                t.AccentHex,
                t.AccentHoverHex,
                t.IsLight ? "#22000000" : "#26FFFFFF",
                B(t.AccentOnFillHex), false, () => SaveAndClose(), out d3);
            btnSave.Height = 34;
            btnSave.MinWidth = 108;

            Grid.SetColumn(btnTest, 0);
            Grid.SetColumn(btnCancel, 2);
            Grid.SetColumn(btnSave, 3);
            btnRow.Children.Add(btnTest);
            btnRow.Children.Add(btnCancel);
            btnRow.Children.Add(btnSave);
            footerBar.Child = btnRow;

            Grid.SetRow(footerBar, 2);
            rootGrid.Children.Add(footerBar);

            root.Child = rootGrid;
            Content = root;
        }

        private UIElement BuildThemeDropdown()
        {
            var t = _theme;
            var normalBg = B(t.CtrlBg);
            var hoverBg = B(t.CtrlHover);

            var trigger = new Border
            {
                Height = 32,
                MinWidth = 178,
                Background = normalBg,
                BorderBrush = B(t.CtrlBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            trigger.MouseEnter += (s, e) => trigger.Background = hoverBg;
            trigger.MouseLeave += (s, e) => trigger.Background = normalBg;

            var trigGrid = new Grid();
            trigGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            trigGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            trigGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var swatch = MakeThemeSwatch(t.SwatchSurfaceHex, t.SwatchAccentHex, t.IsLight);
            swatch.Margin = new Thickness(0, 0, 8, 0);

            var lblCur = new TextBlock
            {
                Text = ThemeManager.GetDisplayName(_selectedThemeId),
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = B(t.FgMain),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var chevron = new TextBlock
            {
                Text = "\uE70D",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10,
                Foreground = B(t.FgMuted),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 1, 0, 0)
            };

            Grid.SetColumn(swatch, 0);
            Grid.SetColumn(lblCur, 1);
            Grid.SetColumn(chevron, 2);
            trigGrid.Children.Add(swatch);
            trigGrid.Children.Add(lblCur);
            trigGrid.Children.Add(chevron);
            trigger.Child = trigGrid;

            var menuList = new StackPanel();
            foreach (var preset in ThemeManager.Presets)
            {
                string presetId = preset.Id;
                var pal = ThemeManager.Resolve(presetId, false);
                bool isSel = (presetId == _selectedThemeId);

                var itemNormal = isSel ? B(t.AccentSoftBgHex) : B("#00FFFFFF");
                var itemHover = B(t.FooterHover);

                var itemBorder = new Border
                {
                    Background = itemNormal,
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(9, 7, 10, 7),
                    Margin = new Thickness(0, 1, 0, 1),
                    Cursor = Cursors.Hand
                };
                itemBorder.MouseEnter += (s, e) => { if (!isSel) itemBorder.Background = itemHover; };
                itemBorder.MouseLeave += (s, e) => { itemBorder.Background = itemNormal; };
                itemBorder.MouseLeftButtonUp += (s, e) => { e.Handled = true; SelectTheme(presetId); };

                var ig = new Grid();
                ig.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                ig.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ig.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var sw = MakeThemeSwatch(pal.SwatchSurfaceHex, pal.SwatchAccentHex, pal.IsLight);
                sw.Margin = new Thickness(0, 0, 10, 0);

                var txtStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                txtStack.Children.Add(new TextBlock
                {
                    Text = preset.Name,
                    FontSize = 12.5,
                    FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = B(t.FgMain)
                });
                txtStack.Children.Add(new TextBlock
                {
                    Text = preset.Description,
                    FontSize = 10.5,
                    Foreground = B(t.FgMuted),
                    Margin = new Thickness(0, 1, 0, 0)
                });

                Grid.SetColumn(sw, 0);
                Grid.SetColumn(txtStack, 1);
                ig.Children.Add(sw);
                ig.Children.Add(txtStack);

                if (isSel)
                {
                    var chk = new TextBlock
                    {
                        Text = "\uE73E",
                        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                        FontSize = 12,
                        Foreground = B(t.AccentHex),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(10, 0, 0, 0)
                    };
                    Grid.SetColumn(chk, 2);
                    ig.Children.Add(chk);
                }

                itemBorder.Child = ig;
                menuList.Children.Add(itemBorder);
            }

            var popupShell = new Border
            {
                Background = B(t.DropdownBg),
                BorderBrush = B(t.DropdownBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(5),
                MinWidth = 264,
                Child = menuList
            };

            _themePopup = new Popup
            {
                PlacementTarget = trigger,
                Placement = PlacementMode.Bottom,
                VerticalOffset = 4,
                AllowsTransparency = true,
                StaysOpen = false,
                PopupAnimation = PopupAnimation.Fade,
                Child = popupShell
            };

            trigger.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            trigger.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_updateIntervalPopup != null) _updateIntervalPopup.IsOpen = false;
                _themePopup.IsOpen = !_themePopup.IsOpen;
            };

            var host = new Grid();
            host.Children.Add(trigger);
            host.Children.Add(_themePopup);
            return host;
        }

        private UIElement BuildUpdateIntervalDropdown()
        {
            var t = _theme;
            var normalBg = B(t.CtrlBg);
            var hoverBg = B(t.CtrlHover);

            var trigger = new Border
            {
                Height = 32,
                MinWidth = 148,
                Background = normalBg,
                BorderBrush = B(t.CtrlBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            trigger.MouseEnter += (s, e) => trigger.Background = hoverBg;
            trigger.MouseLeave += (s, e) => trigger.Background = normalBg;

            var trigGrid = new Grid();
            trigGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            trigGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lblCur = new TextBlock
            {
                Text = PanelConfig.GetUpdateIntervalLabel(_updateCheckMinutes),
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = B(t.FgMain),
                VerticalAlignment = VerticalAlignment.Center
            };
            var chevron = new TextBlock
            {
                Text = "\uE70D",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 10,
                Foreground = B(t.FgMuted),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 1, 0, 0)
            };

            Grid.SetColumn(lblCur, 0);
            Grid.SetColumn(chevron, 1);
            trigGrid.Children.Add(lblCur);
            trigGrid.Children.Add(chevron);
            trigger.Child = trigGrid;

            var menuList = new StackPanel();
            foreach (int mins in PanelConfig.AllowedUpdateCheckMinutes)
            {
                int itemMins = mins;
                bool isSel = (itemMins == _updateCheckMinutes);
                var itemNormal = isSel ? B(t.AccentSoftBgHex) : B("#00FFFFFF");
                var itemHover = B(t.FooterHover);

                var itemBorder = new Border
                {
                    Background = itemNormal,
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 1, 0, 1),
                    Cursor = Cursors.Hand
                };
                itemBorder.MouseEnter += (s, e) => { if (!isSel) itemBorder.Background = itemHover; };
                itemBorder.MouseLeave += (s, e) => { itemBorder.Background = itemNormal; };
                itemBorder.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
                itemBorder.MouseLeftButtonUp += (s, e) => { e.Handled = true; SelectUpdateInterval(itemMins); };

                var ig = new Grid();
                ig.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ig.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var lbl = new TextBlock
                {
                    Text = PanelConfig.GetUpdateIntervalLabel(itemMins),
                    FontSize = 12.5,
                    FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = B(t.FgMain),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(lbl, 0);
                ig.Children.Add(lbl);

                if (isSel)
                {
                    var chk = new TextBlock
                    {
                        Text = "\uE73E",
                        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                        FontSize = 12,
                        Foreground = B(t.AccentHex),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(12, 0, 0, 0)
                    };
                    Grid.SetColumn(chk, 1);
                    ig.Children.Add(chk);
                }

                itemBorder.Child = ig;
                menuList.Children.Add(itemBorder);
            }

            var popupShell = new Border
            {
                Background = B(t.DropdownBg),
                BorderBrush = B(t.DropdownBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(5),
                MinWidth = 176,
                Child = menuList
            };

            _updateIntervalPopup = new Popup
            {
                PlacementTarget = trigger,
                Placement = PlacementMode.Top,
                VerticalOffset = -4,
                AllowsTransparency = true,
                StaysOpen = false,
                PopupAnimation = PopupAnimation.Fade,
                Child = popupShell
            };

            trigger.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            trigger.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (_themePopup != null) _themePopup.IsOpen = false;
                _updateIntervalPopup.IsOpen = !_updateIntervalPopup.IsOpen;
            };

            var host = new Grid();
            host.Children.Add(trigger);
            host.Children.Add(_updateIntervalPopup);
            return host;
        }

        private static Border MakeThemeSwatch(string surfaceHex, string accentHex, bool surfaceIsLight)
        {
            var outer = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = B(surfaceHex),
                BorderBrush = B(surfaceIsLight ? "#36000000" : "#36FFFFFF"),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            outer.Child = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = B(accentHex),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            return outer;
        }

        private UIElement MakeSubToggleRow(string glyph, string title, string subtitle, bool initial, Action<bool> onChanged, Brush fgMain, Brush fgMuted)
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var ico = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = fgMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Width = 22,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };

            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            txt.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                Foreground = fgMain,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            txt.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 10.5,
                Foreground = fgMuted,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var toggle = MakeFluentToggle(initial, onChanged);
            Grid.SetColumn(ico, 0);
            Grid.SetColumn(txt, 1);
            Grid.SetColumn(toggle, 2);
            g.Children.Add(ico);
            g.Children.Add(txt);
            g.Children.Add(toggle);
            return g;
        }

        private UIElement MakeFluentToggle(bool initial, Action<bool> onChanged)
        {
            bool state = initial;
            var t = _theme;

            var track = new Border
            {
                Width = 40,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(3),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            var thumb = new Ellipse
            {
                Width = 12,
                Height = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            track.Child = thumb;

            Action updateVisual = () =>
            {
                if (state)
                {
                    track.Background = B(t.AccentHex);
                    track.BorderBrush = B(t.AccentHex);
                    thumb.Fill = B(t.AccentOnFillHex);
                    thumb.HorizontalAlignment = HorizontalAlignment.Right;
                }
                else
                {
                    track.Background = B(t.CtrlBg);
                    track.BorderBrush = B(t.InputLineIdle);
                    thumb.Fill = B(t.FgMuted);
                    thumb.HorizontalAlignment = HorizontalAlignment.Left;
                }
            };
            updateVisual();

            track.MouseEnter += (s, e) =>
            {
                track.Background = state ? B(t.AccentHoverHex) : B(t.CtrlHover);
            };
            track.MouseLeave += (s, e) => updateVisual();
            track.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                state = !state;
                updateVisual();
                if (onChanged != null) onChanged(state);
            };

            return track;
        }

        private void StepPoll(int delta)
        {
            int cur = 10;
            int.TryParse((_tbPoll.Text ?? "").Trim(), out cur);
            int step = (cur >= 30 && delta > 0) || (cur > 30 && delta < 0) ? 5 : 1;
            int next = cur + delta * step;
            if (next < 3) next = 3;
            if (next > 300) next = 300;
            _tbPoll.Text = next.ToString();
        }

        private Border MakeSettingsCard(UIElement child, string bgHex, string borderHex, Thickness margin)
        {
            return new Border
            {
                Background = B(bgHex),
                BorderBrush = B(borderHex),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = margin,
                Child = child
            };
        }

        private Grid MakeCardHeader(string glyph, string title, string subtitle, Brush fgMain, Brush fgMuted, Brush fgAccent, UIElement rightElement)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (rightElement != null)
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var ic = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15.5,
                Foreground = fgAccent,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = fgMain
            });
            textStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                Foreground = fgMuted,
                Margin = new Thickness(0, 1, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            Grid.SetColumn(ic, 0);
            Grid.SetColumn(textStack, 1);
            g.Children.Add(ic);
            g.Children.Add(textStack);
            if (rightElement != null)
            {
                Grid.SetColumn(rightElement, 2);
                g.Children.Add(rightElement);
            }
            return g;
        }

        private TextBox MakeFluentTextBox(string text, Brush fg, string accentHex, out Border shell)
        {
            var tb = new TextBox
            {
                Text = text ?? "",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = fg,
                CaretBrush = fg,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            shell = WrapFluentInputShell(tb, accentHex, tb, null);
            return tb;
        }

        private Border WrapFluentInputShell(UIElement inner, string accentHex, Control focusTargetA, Control focusTargetB)
        {
            var bgNormal = B(_theme.InputBg);
            var bgFocus = B(_theme.InputFocusBg);
            var bdNormal = B(_theme.InputBorder);
            var lineIdle = B(_theme.InputLineIdle);
            var lineAccent = B(accentHex);

            var bottomLine = new Border
            {
                Height = 1,
                Background = lineIdle,
                VerticalAlignment = VerticalAlignment.Bottom
            };

            var contentGrid = new Grid();
            contentGrid.Children.Add(inner);
            contentGrid.Children.Add(bottomLine);

            var shell = new Border
            {
                Height = 34,
                Background = bgNormal,
                BorderBrush = bdNormal,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                ClipToBounds = true,
                Child = contentGrid
            };

            Action<bool> setFocused = focused =>
            {
                shell.Background = focused ? bgFocus : bgNormal;
                bottomLine.Height = focused ? 2 : 1;
                bottomLine.Background = focused ? lineAccent : lineIdle;
            };

            if (focusTargetA != null)
            {
                focusTargetA.GotKeyboardFocus += (s, e) => setFocused(true);
                focusTargetA.LostKeyboardFocus += (s, e) => setFocused(false);
            }
            if (focusTargetB != null)
            {
                focusTargetB.GotKeyboardFocus += (s, e) => setFocused(true);
                focusTargetB.LostKeyboardFocus += (s, e) => setFocused(false);
            }

            return shell;
        }

        private string GetTokenText()
        {
            if (_pbToken == null || _tbTokenPlain == null) return "";
            return (_tokenVisible ? _tbTokenPlain.Text : _pbToken.Password ?? "").Trim();
        }

        private void SetTokenText(string val)
        {
            _syncingToken = true;
            _pbToken.Password = val ?? "";
            _tbTokenPlain.Text = val ?? "";
            _syncingToken = false;
        }

        private void ToggleTokenVisibility()
        {
            _tokenVisible = !_tokenVisible;
            if (_tokenVisible)
            {
                _tbTokenPlain.Text = _pbToken.Password;
                _pbToken.Visibility = Visibility.Collapsed;
                _tbTokenPlain.Visibility = Visibility.Visible;
                if (_eyeGlyph != null) _eyeGlyph.Text = "\uED1A";
            }
            else
            {
                _pbToken.Password = _tbTokenPlain.Text;
                _tbTokenPlain.Visibility = Visibility.Collapsed;
                _pbToken.Visibility = Visibility.Visible;
                if (_eyeGlyph != null) _eyeGlyph.Text = "\uE7B3";
            }
        }

        private PanelConfig BuildDraftConfig()
        {
            int poll = 10;
            int.TryParse((_tbPoll.Text ?? "").Trim(), out poll);
            if (poll < 3) poll = 3;
            if (poll > 300) poll = 300;
            return new PanelConfig
            {
                RouterUrl = (_tbUrl.Text ?? "").Trim(),
                Token = GetTokenText(),
                PollSeconds = poll,
                Theme = _selectedThemeId,
                CenterStart = _centerStart,
                UpdateCheckMinutes = _updateCheckMinutes,
                NotifyEnabled = _notifyEnabled,
                NotifyGrid = _notifyGrid,
                NotifyBattery = _notifyBattery,
                NotifyStationStuck = _notifyStationStuck,
                NotifyInternet = _notifyInternet,
                NotifyUpdates = _notifyUpdates,
                HomeName = _baseConfig.HomeName,
                StationName = _baseConfig.StationName,
                Isp1Name = _baseConfig.Isp1Name,
                Isp2Name = _baseConfig.Isp2Name,
                LteName = _baseConfig.LteName
            };
        }

        private void SetStatus(string msg, string severity)
        {
            _lastStatusMsg = msg ?? "";
            _lastStatusSev = severity ?? "info";

            if (string.IsNullOrEmpty(msg))
            {
                _statusBar.Visibility = Visibility.Collapsed;
                return;
            }
            _lblTestStatus.Text = msg;
            bool isLight = _theme.IsLight;
            if (severity == "ok")
            {
                _statusIcon.Text = "\uE930";
                _statusIcon.Foreground = B(_theme.SemGreen);
                _statusBar.Background = B(isLight ? "#1815803D" : "#2210B981");
                _statusBar.BorderBrush = B(isLight ? "#3615803D" : "#4434D399");
            }
            else if (severity == "warn")
            {
                _statusIcon.Text = "\uE7BA";
                _statusIcon.Foreground = B(_theme.SemAmber);
                _statusBar.Background = B(isLight ? "#18B45309" : "#22FBBF24");
                _statusBar.BorderBrush = B(isLight ? "#36B45309" : "#44FBBF24");
            }
            else if (severity == "err")
            {
                _statusIcon.Text = "\uEA39";
                _statusIcon.Foreground = B(_theme.SemRed);
                _statusBar.Background = B(isLight ? "#18DC2626" : "#24F87171");
                _statusBar.BorderBrush = B(isLight ? "#36DC2626" : "#48F87171");
            }
            else
            {
                _statusIcon.Text = "\uE946";
                _statusIcon.Foreground = B(_theme.AccentHex);
                _statusBar.Background = B(_theme.AccentSoftBgHex);
                _statusBar.BorderBrush = B(_theme.CardBorder);
            }
            _statusBar.Visibility = Visibility.Visible;
        }

        public void ApplyExternalUpdateResult(UpdateCheckResult res)
        {
            if (_updateBusy || res == null || !res.Success) return;
            _updateInfo = res;
            RefreshThemeVisuals();
        }

        private void CheckForUpdates()
        {
            if (_updateBusy) return;
            _updateBusy = true;
            SetStatus("Проверка обновлений на GitHub...", "info");
            RefreshThemeVisuals();

            ThreadPool.QueueUserWorkItem(_ =>
            {
                var res = AppUpdater.CheckLatest();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _updateBusy = false;
                    if (res.Success)
                    {
                        _updateInfo = res;
                        if (_onUpdateChecked != null) _onUpdateChecked(res);
                        if (res.HasUpdate)
                            SetStatus(string.Format("Доступна новая версия v{0}! Нажмите «Обновить» для установки и перезапуска.", res.LatestVersion), "ok");
                        else if (!string.IsNullOrEmpty(res.Error))
                            SetStatus(res.Error + " (текущая v" + AppUpdater.CurrentVersion + ").", "info");
                        else
                            SetStatus("Установлена последняя версия (v" + AppUpdater.CurrentVersion + ").", "ok");
                    }
                    else
                    {
                        SetStatus("Не удалось проверить обновления: " + (res.Error ?? "ошибка сети"), "err");
                    }
                    RefreshThemeVisuals();
                }));
            });
        }

        private void InstallLockScreenWidget()
        {
            if (_lockWidgetBusy || _updateBusy) return;
            _lockWidgetBusy = true;
            SetStatus("Подготовка к установке виджета экрана блокировки...", "info");
            RefreshThemeVisuals();

            var info = _updateInfo;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    LockScreenWidgetManager.InstallOrUpdate(info, false, msg =>
                    {
                        Dispatcher.BeginInvoke(new Action(() => SetStatus(msg, "info")));
                    });
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _lockWidgetBusy = false;
                        SetStatus("Виджет экрана блокировки установлен! Нажмите «Настроить», чтобы добавить его в Windows.", "ok");
                        RefreshThemeVisuals();
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _lockWidgetBusy = false;
                        SetStatus("Не удалось установить виджет: " + ex.Message, "err");
                        RefreshThemeVisuals();
                    }));
                }
            });
        }

        private void UninstallLockScreenWidget()
        {
            if (_lockWidgetBusy || _updateBusy) return;
            _lockWidgetBusy = true;
            SetStatus("Удаление виджета экрана блокировки...", "info");
            RefreshThemeVisuals();

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    LockScreenWidgetManager.Uninstall();
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _lockWidgetBusy = false;
                        SetStatus("Виджет экрана блокировки удалён.", "ok");
                        RefreshThemeVisuals();
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _lockWidgetBusy = false;
                        SetStatus("Ошибка удаления: " + ex.Message, "err");
                        RefreshThemeVisuals();
                    }));
                }
            });
        }

        private void StartDownloadAndApplyUpdate()
        {
            if (_updateBusy || _lockWidgetBusy || _updateInfo == null || !_updateInfo.HasUpdate) return;
            _updateBusy = true;
            SetStatus("Скачивание версии v" + _updateInfo.LatestVersion + " и проверка SHA-256...", "info");
            RefreshThemeVisuals();

            var info = _updateInfo;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string newPath = AppUpdater.DownloadAndVerify(info);
                    if (LockScreenWidgetManager.IsInstalled() && LockScreenWidgetManager.IsDeveloperModeEnabled())
                    {
                        try
                        {
                            LockScreenWidgetManager.InstallOrUpdate(info, true, msg =>
                            {
                                Dispatcher.BeginInvoke(new Action(() => SetStatus(msg, "info")));
                            });
                        }
                        catch { }
                    }
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        SetStatus("Обновление готово — перезапуск приложения...", "ok");
                        AppUpdater.LaunchSwapScriptAndExit(newPath, () =>
                        {
                            if (_onBeforeUpdateRestart != null) _onBeforeUpdateRestart();
                        });
                    }));
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _updateBusy = false;
                        SetStatus("Ошибка обновления: " + ex.Message, "err");
                        RefreshThemeVisuals();
                    }));
                }
            });
        }

        private void RunConnectionTest()
        {
            var cfg = BuildDraftConfig();
            if (string.IsNullOrEmpty(cfg.Token))
            {
                SetStatus("Укажите токен авторизации перед проверкой.", "warn");
                return;
            }
            SetStatus("Проверка подключения к " + cfg.GetBaseUrl() + "...", "info");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string msg;
                string sev;
                try
                {
                    bool unauth;
                    PanelWindow.FetchRawJson(cfg.GetApiUrl(), cfg.Token, out unauth);
                    if (unauth)
                    {
                        msg = "Токен отклонён роутером (HTTP 401). Проверьте токен или выпустите новый.";
                        sev = "err";
                    }
                    else
                    {
                        msg = "Подключение успешно — токен принят роутером!";
                        sev = "ok";
                    }
                }
                catch (Exception ex)
                {
                    msg = "Не удалось подключиться: " + ex.Message;
                    sev = "err";
                }
                Dispatcher.BeginInvoke(new Action(() => SetStatus(msg, sev)));
            });
        }

        private void SaveAndClose()
        {
            _saved = true;
            var cfg = BuildDraftConfig();
            _onSaved(cfg);
            Close();
        }

        private static Border MakeFluentButton(string glyph, string text, string bgHex, string hoverHex, string borderHex, Brush fg, bool iconOnly, Action onClick, out TextBlock glyphTb)
        {
            glyphTb = null;
            var normal = B(bgHex);
            var hover = B(hoverHex);
            var b = new Border
            {
                Background = normal,
                BorderBrush = B(borderHex),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = iconOnly ? new Thickness(0) : new Thickness(12, 0, 12, 0),
                Cursor = Cursors.Hand
            };
            b.MouseEnter += (s, e) => b.Background = hover;
            b.MouseLeave += (s, e) => b.Background = normal;
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; onClick(); };

            var sp = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!string.IsNullOrEmpty(glyph))
            {
                glyphTb = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13,
                    Foreground = fg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = string.IsNullOrEmpty(text) ? new Thickness(0) : new Thickness(0, 0, 7, 0)
                };
                sp.Children.Add(glyphTb);
            }
            if (!string.IsNullOrEmpty(text))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = text,
                    FontSize = 12.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = fg,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            b.Child = sp;
            return b;
        }
    }

    public class PanelWindow : Window
    {
        private const double PanelWidthDip = 292.0;
        private const double GapPx = 5.0;
        private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunRegName = "HomeDashboardPanel";

        private PanelConfig _config;
        private ThemePalette _theme;
        private string _activeThemeId = "system";
        private DispatcherTimer _pollTimer;
        private DispatcherTimer _dataTimer;
        private int _fetchInFlight = 0;
        private DateTime _lastSuccessUtc = DateTime.MinValue;
        private bool _hasLiveData = false;

        private System.Windows.Forms.NotifyIcon _trayIcon;
        private IntPtr _currentIconHandle = IntPtr.Zero;

        private bool _isAttachedToStart = false;
        private bool _isPinnedStandalone = false;
        private uint _cachedPid = 0;
        private string _cachedProcName = "";
        private Native.RECT _cachedStartRect;

        private DashboardData _data;

        // UI refs
        private Ellipse _headerDot;
        private Border _headerBadgeBorder;
        private TextBlock _lblHeaderTitle;
        private TextBlock _lblVoltPill;
        private Ellipse _voltPillDot;
        private TextBlock _lblSocPill;
        private Border _battMiniFill;
        private TextBlock _lblWanPill;
        private Ellipse _wanPillDot;
        private TextBlock _lblSubStatus;

        private TextBlock _lblGridTitle;
        private TextBlock _lblGridSub;
        private TextBlock _lblGridValue;
        private Border _icGridBorder;
        private TextBlock _icGridTxt;

        private TextBlock _lblBattTitle;
        private TextBlock _lblBattSub;
        private TextBlock _lblBattValue;
        private Border _icBattBorder;
        private TextBlock _icBattTxt;
        private Border _battProgressFill;
        private ColumnDefinition _battFillCol;
        private ColumnDefinition _battEmptyCol;

        private TextBlock _lblNetTitle;
        private TextBlock _lblNetSub;
        private TextBlock _lblNetValue;
        private Border _icNetBorder;
        private TextBlock _icNetTxt;
        private Border _netTimelineWrap;
        private Grid _netTimelineGrid;

        private TextBlock _lblStatUptime;
        private TextBlock _lblStatSummary;
        private Border _gridTimelineWrap;
        private Grid _gridTimelineGrid;

        private StackPanel _eventsPanel;
        private Grid _mainContentGrid;
        private Border _authOverlay;
        private Border _authIconBadge;
        private TextBlock _authIconGlyph;
        private TextBlock _authTitle;
        private TextBlock _authDesc;
        private TextBlock _authPrimaryBtnText;
        private Border _authRetryBtn;
        private Border _btnSettings;
        private Ellipse _settingsUpdateDot;
        private UpdateCheckResult _latestUpdate;
        private SettingsWindow _settingsWin;
        private DashboardWindow _dashboardWin;
        private DispatcherTimer _updateTimer;
        private int _updateCheckInFlight = 0;

        // Windows notification state tracking (no alerts on initial poll)
        private bool _notifyBaselineReady = false;
        private bool _prevGridOn = true;
        private bool _prevPowerStuck = false;
        private string _prevNetKey = "";
        private int _lowBatAlertLevel = 0;
        private DateTime _lastGridNotifyUtc = DateTime.MinValue;
        private DateTime _lastNetNotifyUtc = DateTime.MinValue;
        private DateTime _lastStuckNotifyUtc = DateTime.MinValue;
        private string _notifiedUpdateVersion = "";
        private string _lastNotifyAction = "dashboard";

        public PanelWindow()
        {
            _config = LoadConfig();
            Title = _config.HomeName;
            Width = PanelWidthDip;
            Height = 760;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            _activeThemeId = ThemeManager.NormalizeId(_config.Theme);
            _theme = ThemeManager.Resolve(_activeThemeId, true);
            Foreground = BrushFromHex(_theme.FgMain);

            BuildUI();
            SetupTrayIcon();

            _data = LoadInitialPlaceholder();
            ApplyData(_data);

            SourceInitialized += OnSourceInitialized;
            Closing += (s, e) => { CleanupTray(); };

            // Keep hidden offscreen until Start opens or tray clicked
            Left = -30000;
            Top = -30000;
            Opacity = 0;

            LoadSavedLayout();

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _pollTimer.Tick += PollTick;
            _pollTimer.Start();

            int pollSec = Math.Max(3, Math.Min(300, _config.PollSeconds));
            _dataTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(pollSec) };
            _dataTimer.Tick += (s, e) => TriggerRefresh(false);
            _dataTimer.Start();

            TriggerRefresh(false);

            // Silent GitHub release check: 5s after startup, then periodically according to UpdateCheckMinutes
            ConfigureUpdateTimer(true);
        }

        private void ConfigureUpdateTimer(bool includeStartupCheck)
        {
            if (_updateTimer != null)
            {
                _updateTimer.Stop();
                _updateTimer = null;
            }

            int mins = PanelConfig.NormalizeUpdateCheckMinutes(_config != null ? _config.UpdateCheckMinutes : 180);
            if (mins <= 0) return;

            TimeSpan period = TimeSpan.FromMinutes(mins);
            _updateTimer = new DispatcherTimer
            {
                Interval = includeStartupCheck ? TimeSpan.FromSeconds(5) : period
            };
            bool isStartupTick = includeStartupCheck;
            _updateTimer.Tick += (s, e) =>
            {
                if (isStartupTick)
                {
                    isStartupTick = false;
                    _updateTimer.Interval = period;
                }
                TriggerUpdateCheck();
            };
            _updateTimer.Start();
        }

        private void TriggerUpdateCheck()
        {
            if (Interlocked.CompareExchange(ref _updateCheckInFlight, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var res = AppUpdater.CheckLatest();
                    if (res != null && res.Success)
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            _latestUpdate = res;
                            UpdateSettingsBadgeVisual();
                            if (_settingsWin != null) _settingsWin.ApplyExternalUpdateResult(res);
                            if (res.HasUpdate
                                && _config != null
                                && _config.NotifyEnabled
                                && _config.NotifyUpdates
                                && !string.Equals(_notifiedUpdateVersion, res.LatestVersion, StringComparison.OrdinalIgnoreCase))
                            {
                                _notifiedUpdateVersion = res.LatestVersion;
                                ShowWindowsNotification(
                                    "Доступно обновление v" + res.LatestVersion,
                                    "Нажмите, чтобы открыть настройки и установить новую версию.",
                                    System.Windows.Forms.ToolTipIcon.Info,
                                    "settings");
                            }
                        }));
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _updateCheckInFlight, 0);
                }
            });
        }

        private void UpdateSettingsBadgeVisual()
        {
            bool hasUpd = (_latestUpdate != null && _latestUpdate.HasUpdate);
            if (_settingsUpdateDot != null)
                _settingsUpdateDot.Visibility = hasUpd ? Visibility.Visible : Visibility.Collapsed;
            if (_btnSettings != null)
                _btnSettings.ToolTip = hasUpd
                    ? ("Настройки панели · Доступно обновление v" + _latestUpdate.LatestVersion)
                    : "Настройки панели";
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;

            // ToolWindow + NoActivate so Start menu stays open when we appear
            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            ex |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex);

            // True Windows 11 Start-Menu-style Acrylic glassmorphism (always active even with WS_EX_NOACTIVATE)
            Native.ApplyWin11AcrylicGlass(hwnd, _theme.IsLight, true, _theme.DwmBorderColor);

            if (_config != null && _config.CenterStart)
                EnsureStartMenuShift();

            var src = HwndSource.FromHwnd(hwnd);
            if (src != null)
            {
                src.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg == Native.WM_SETTINGCHANGE || msg == Native.WM_DWMCOLORIZATIONCOLORCHANGED)
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_activeThemeId == "system")
                                ApplyTheme("system");
                            else if (_data != null)
                                UpdateTrayIcon(_data);
                        }));
                    }
                    return IntPtr.Zero;
                });
            }
        }

        private void ApplyTheme(string themeId)
        {
            _activeThemeId = ThemeManager.NormalizeId(themeId);
            _theme = ThemeManager.Resolve(_activeThemeId, true);
            Foreground = BrushFromHex(_theme.FgMain);

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                Native.UpdateWin11GlassTheme(hwnd, _theme.IsLight, _theme.DwmBorderColor);

            BuildUI();
            if (_data != null)
                ApplyData(_data);
            if (_dashboardWin != null)
            {
                try { _dashboardWin.UpdateConfigAndTheme(_config, _activeThemeId); } catch { }
            }
        }

        private string MapSemanticColor(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return _theme.FgMuted;
            string u = hex.Trim().ToUpperInvariant();
            if (u == "#34D399") return _theme.SemGreen;
            if (u == "#FBBF24") return _theme.SemAmber;
            if (u == "#F87171") return _theme.SemRed;
            if (u == "#60A5FA") return _theme.AccentHex;
            if (u == "#A1A1AA" || u == "#71717A") return _theme.FgMuted;
            return hex;
        }

        private static SolidColorBrush BrushFromHex(string hex)
        {
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        }

        private void BuildUI()
        {
            var t = _theme ?? ThemeManager.Resolve("system", true);

            // Live DWM Desktop Acrylic glass shell themed to Windows system or preset
            var rootBorder = new Border
            {
                Background = BrushFromHex(t.PanelGlassBg)
            };

            var rootGrid = new Grid();
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Scroll content
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer

            // === HEADER (Phone Link centered header aesthetic) ===
            var headerStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(16, 24, 16, 16)
            };

            _headerBadgeBorder = new Border
            {
                Width = 54,
                Height = 54,
                CornerRadius = new CornerRadius(14),
                Background = BrushFromHex(t.BadgeBg),
                BorderBrush = BrushFromHex(t.AccentHex),
                BorderThickness = new Thickness(1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "Открыть дашборд"
            };
            _headerBadgeBorder.MouseLeftButtonUp += (s, e) => OpenDashboard();

            var houseCanvas = new Canvas { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var roof = new Polyline
            {
                Points = new PointCollection { new Point(4, 15), new Point(16, 4), new Point(28, 15) },
                Stroke = BrushFromHex(t.BadgeStroke),
                StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            var walls = new Polyline
            {
                Points = new PointCollection { new Point(8, 12.5), new Point(8, 26), new Point(24, 26), new Point(24, 12.5) },
                Stroke = BrushFromHex(t.BadgeStroke),
                StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            _headerDot = new Ellipse { Width = 7, Height = 7, Fill = BrushFromHex(t.SemGreen) };
            Canvas.SetLeft(_headerDot, 12.5);
            Canvas.SetTop(_headerDot, 15.5);
            houseCanvas.Children.Add(roof);
            houseCanvas.Children.Add(walls);
            houseCanvas.Children.Add(_headerDot);
            _headerBadgeBorder.Child = houseCanvas;
            headerStack.Children.Add(_headerBadgeBorder);

            _lblHeaderTitle = new TextBlock
            {
                Text = _config != null ? _config.HomeName : "Умный дом",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 6),
                Foreground = BrushFromHex(t.FgMain)
            };
            headerStack.Children.Add(_lblHeaderTitle);

            // Compact 3-pill status line (matches Phone Link: Check + BT + Battery 57%)
            var pillRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            _voltPillDot = new Ellipse { Width = 9, Height = 9, Fill = BrushFromHex(t.SemGreen), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
            _lblVoltPill = new TextBlock { Text = "229 В", FontSize = 12, Foreground = BrushFromHex(t.FgSecondary), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };

            // Mini battery icon
            var battWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
            var battShell = new Border
            {
                Width = 18,
                Height = 10,
                CornerRadius = new CornerRadius(2),
                BorderBrush = BrushFromHex(t.FgMuted),
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(1.2)
            };
            _battMiniFill = new Border { Background = BrushFromHex(t.SemGreen), CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left, Width = 13 };
            battShell.Child = _battMiniFill;
            var battCap = new Border { Width = 2, Height = 4, Background = BrushFromHex(t.FgMuted), CornerRadius = new CornerRadius(0, 1, 1, 0), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 0, 0) };
            battWrap.Children.Add(battShell);
            battWrap.Children.Add(battCap);
            _lblSocPill = new TextBlock { Text = "97 %", FontSize = 12, Foreground = BrushFromHex(t.FgSecondary), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };

            _wanPillDot = new Ellipse { Width = 8, Height = 8, Fill = BrushFromHex(t.AccentHex), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
            _lblWanPill = new TextBlock { Text = "WAN", FontSize = 12, Foreground = BrushFromHex(t.FgSecondary), VerticalAlignment = VerticalAlignment.Center };

            pillRow.Children.Add(_voltPillDot);
            pillRow.Children.Add(_lblVoltPill);
            pillRow.Children.Add(battWrap);
            pillRow.Children.Add(_lblSocPill);
            pillRow.Children.Add(_wanPillDot);
            pillRow.Children.Add(_lblWanPill);
            headerStack.Children.Add(pillRow);

            _lblSubStatus = new TextBlock
            {
                Text = "Демо-режим · роутер ещё не подключён",
                FontSize = 11,
                Foreground = BrushFromHex(t.FgMuted),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0)
            };
            headerStack.Children.Add(_lblSubStatus);

            Grid.SetRow(headerStack, 0);
            rootGrid.Children.Add(headerStack);

            // === MIDDLE SCROLLABLE CONTENT ===
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var contentStack = new StackPanel
            {
                Margin = new Thickness(16, 0, 16, 10)
            };

            // 1. Grid 220V card (minimalist: short status on left, crisp voltage KPI on right)
            var gridCard = MakeInteractiveCard(out _icGridBorder, out _icGridTxt, "\uE945", t.SemGreen, out _lblGridTitle, out _lblGridSub, null, out _lblGridValue);
            contentStack.Children.Add(gridCard);

            // 2. Power station card (dynamic station name + right KPI "%" + full-width progress bar)
            var battBarBg = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = BrushFromHex(t.TrackBg),
                Margin = new Thickness(0, 6, 0, 0),
                ClipToBounds = true
            };
            var battBarGrid = new Grid();
            _battFillCol = new ColumnDefinition { Width = new GridLength(97, GridUnitType.Star) };
            _battEmptyCol = new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) };
            battBarGrid.ColumnDefinitions.Add(_battFillCol);
            battBarGrid.ColumnDefinitions.Add(_battEmptyCol);
            _battProgressFill = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = BrushFromHex(t.SemGreen)
            };
            Grid.SetColumn(_battProgressFill, 0);
            battBarGrid.Children.Add(_battProgressFill);
            battBarBg.Child = battBarGrid;

            var battCard = MakeInteractiveCard(out _icBattBorder, out _icBattTxt, "\uE83F", t.SemGreen, out _lblBattTitle, out _lblBattSub, battBarBg, out _lblBattValue);
            contentStack.Children.Add(battCard);

            // 3. Internet card (Option 2 dots + Option 1 color accents + 24h chronological timeline 00:00–24:00)
            _netTimelineWrap = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = BrushFromHex(t.TrackBg),
                Margin = new Thickness(0, 6, 0, 0),
                ClipToBounds = true
            };
            _netTimelineGrid = new Grid();
            _netTimelineWrap.Child = _netTimelineGrid;

            var netCard = MakeInteractiveCard(out _icNetBorder, out _icNetTxt, "\uE774", t.AccentHex, out _lblNetTitle, out _lblNetSub, _netTimelineWrap, out _lblNetValue);
            contentStack.Children.Add(netCard);

            // 4. Today summary card (Option 3: "Сегодня" + right KPI "%" + 24h outage timeline 00:00–24:00 + compact footer line)
            var kpiCard = new Border
            {
                Background = BrushFromHex(t.CardBg),
                BorderBrush = BrushFromHex(t.CardBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 2, 0, 14),
                Cursor = Cursors.Hand
            };
            AttachHover(kpiCard, t.CardBg, t.CardHover);
            kpiCard.MouseLeftButtonUp += (s, e) => OpenDashboard();

            var kpiOuter = new StackPanel();
            var kpiHeader = new Grid();
            kpiHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            kpiHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lblTodayTitle = new TextBlock
            {
                Text = "Сегодня",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex(t.FgMain),
                VerticalAlignment = VerticalAlignment.Center
            };
            _lblStatUptime = new TextBlock
            {
                Text = "—",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex(t.SemGreen),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(lblTodayTitle, 0);
            Grid.SetColumn(_lblStatUptime, 1);
            kpiHeader.Children.Add(lblTodayTitle);
            kpiHeader.Children.Add(_lblStatUptime);
            kpiOuter.Children.Add(kpiHeader);

            _gridTimelineWrap = new Border
            {
                Height = 5,
                CornerRadius = new CornerRadius(2.5),
                Background = BrushFromHex(t.TrackBg),
                Margin = new Thickness(0, 7, 0, 7),
                ClipToBounds = true
            };
            _gridTimelineGrid = new Grid();
            _gridTimelineWrap.Child = _gridTimelineGrid;
            kpiOuter.Children.Add(_gridTimelineWrap);

            _lblStatSummary = new TextBlock
            {
                Text = "—",
                FontSize = 11.5,
                Foreground = BrushFromHex(t.FgMuted),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            kpiOuter.Children.Add(_lblStatSummary);

            kpiCard.Child = kpiOuter;
            contentStack.Children.Add(kpiCard);

            // 5. Recent Events (like "Недавние" on Phone Link)
            contentStack.Children.Add(new TextBlock
            {
                Text = "Недавние события",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex(t.FgSecondary),
                Margin = new Thickness(4, 4, 0, 8)
            });

            _eventsPanel = new StackPanel();
            contentStack.Children.Add(_eventsPanel);

            scroll.Content = contentStack;
            Grid.SetRow(scroll, 1);
            rootGrid.Children.Add(scroll);

            // === FOOTER (Native Windows 11 Start Menu & Phone Link 65px full-bleed bar) ===
            var footerBorder = new Border
            {
                Height = 65,
                Background = BrushFromHex(t.FooterBg),
                BorderBrush = BrushFromHex(t.FooterBorder),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 0, 14, 0)
            };
            var footerGrid = new Grid();
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btnDash = new Border
            {
                Background = BrushFromHex("#00FFFFFF"),
                CornerRadius = new CornerRadius(6),
                Height = 40,
                Padding = new Thickness(10, 0, 12, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "Открыть дашборд"
            };
            AttachHover(btnDash, "#00FFFFFF", t.FooterHover);
            btnDash.MouseLeftButtonUp += (s, e) => OpenDashboard();
            var btnDashStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            btnDashStack.Children.Add(new TextBlock
            {
                Text = "\uE8A7",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Foreground = BrushFromHex(t.AccentHex)
            });
            btnDashStack.Children.Add(new TextBlock
            {
                Text = "Дашборд",
                FontSize = 13,
                FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = BrushFromHex(t.FgMain)
            });
            btnDash.Child = btnDashStack;

            var rightActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            var btnRefresh = new Border
            {
                Width = 40,
                Height = 40,
                Background = BrushFromHex("#00FFFFFF"),
                CornerRadius = new CornerRadius(6),
                Cursor = Cursors.Hand,
                ToolTip = "Обновить данные",
                Margin = new Thickness(0, 0, 4, 0)
            };
            AttachHover(btnRefresh, "#00FFFFFF", t.FooterHover);
            btnRefresh.MouseLeftButtonUp += (s, e) => TriggerRefresh(true);
            btnRefresh.Child = new TextBlock
            {
                Text = "\uE72C",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = BrushFromHex(t.FgIcon)
            };

            _btnSettings = new Border
            {
                Width = 40,
                Height = 40,
                Background = BrushFromHex("#00FFFFFF"),
                CornerRadius = new CornerRadius(6),
                Cursor = Cursors.Hand,
                ToolTip = "Настройки панели"
            };
            AttachHover(_btnSettings, "#00FFFFFF", t.FooterHover);
            _btnSettings.MouseLeftButtonUp += (s, e) => OpenSettings();
            var settingsIconHost = new Grid();
            settingsIconHost.Children.Add(new TextBlock
            {
                Text = "\uE713",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = BrushFromHex(t.FgIcon)
            });
            _settingsUpdateDot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = BrushFromHex(t.AccentHex),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 7, 7, 0),
                Visibility = Visibility.Collapsed
            };
            settingsIconHost.Children.Add(_settingsUpdateDot);
            _btnSettings.Child = settingsIconHost;
            UpdateSettingsBadgeVisual();

            rightActions.Children.Add(btnRefresh);
            rightActions.Children.Add(_btnSettings);

            Grid.SetColumn(btnDash, 0);
            Grid.SetColumn(rightActions, 1);
            footerGrid.Children.Add(btnDash);
            footerGrid.Children.Add(rightActions);
            footerBorder.Child = footerGrid;

            Grid.SetRow(footerBorder, 2);
            rootGrid.Children.Add(footerBorder);
            _mainContentGrid = rootGrid;

            // === FULL-PANEL AUTH WARNING OVERLAY ===
            _authOverlay = new Border
            {
                Background = Brushes.Transparent,
                Padding = new Thickness(16, 22, 16, 14),
                Visibility = Visibility.Collapsed
            };
            var authCenter = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(8, 0, 8, 12)
            };

            _authIconBadge = new Border
            {
                Width = 62,
                Height = 62,
                CornerRadius = new CornerRadius(16),
                Background = BrushFromHex("#24FBBF24"),
                BorderBrush = BrushFromHex("#66FBBF24"),
                BorderThickness = new Thickness(1.2),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 16)
            };
            _authIconGlyph = new TextBlock
            {
                Text = "\uE8D7",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 26,
                Foreground = BrushFromHex(t.SemAmber),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _authIconBadge.Child = _authIconGlyph;
            authCenter.Children.Add(_authIconBadge);

            _authTitle = new TextBlock
            {
                Text = "Токен не настроен",
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex(t.FgMain),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            authCenter.Children.Add(_authTitle);

            _authDesc = new TextBlock
            {
                Text = "Выпустите токен в веб-дашборде роутера (🔑 Токены) и укажите его в настройках панели.",
                FontSize = 12,
                Foreground = BrushFromHex(t.FgMuted),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Margin = new Thickness(4, 0, 4, 22)
            };
            authCenter.Children.Add(_authDesc);

            var btnAuthCfg = new Border
            {
                Background = BrushFromHex(t.AccentHex),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(14, 9, 14, 9),
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 0, 8)
            };
            AttachHover(btnAuthCfg, t.AccentHex, t.AccentHoverHex);
            btnAuthCfg.MouseLeftButtonUp += (s, e) => OpenSettings();
            var btnAuthCfgStack = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            btnAuthCfgStack.Children.Add(new TextBlock
            {
                Text = "\uE713",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = BrushFromHex(t.AccentOnFillHex),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            });
            _authPrimaryBtnText = new TextBlock
            {
                Text = "Указать токен",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex(t.AccentOnFillHex),
                VerticalAlignment = VerticalAlignment.Center
            };
            btnAuthCfgStack.Children.Add(_authPrimaryBtnText);
            btnAuthCfg.Child = btnAuthCfgStack;
            authCenter.Children.Add(btnAuthCfg);

            var btnAuthDash = new Border
            {
                Background = BrushFromHex(t.CtrlBg),
                BorderBrush = BrushFromHex(t.CtrlBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(14, 8, 14, 8),
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 0, 8)
            };
            AttachHover(btnAuthDash, t.CtrlBg, t.CtrlHover);
            btnAuthDash.MouseLeftButtonUp += (s, e) => OpenDashboard(null, false);
            var btnAuthDashStack = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            btnAuthDashStack.Children.Add(new TextBlock
            {
                Text = "\uE774",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = BrushFromHex(t.FgSecondary),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            });
            btnAuthDashStack.Children.Add(new TextBlock
            {
                Text = "Выпустить токен в LuCI",
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = BrushFromHex(t.FgMain),
                VerticalAlignment = VerticalAlignment.Center
            });
            btnAuthDash.Child = btnAuthDashStack;
            authCenter.Children.Add(btnAuthDash);

            _authRetryBtn = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            AttachHover(_authRetryBtn, "#00FFFFFF", t.FooterHover);
            _authRetryBtn.MouseLeftButtonUp += (s, e) => TriggerRefresh(true);
            _authRetryBtn.Child = new TextBlock
            {
                Text = "Проверить снова",
                FontSize = 12,
                Foreground = BrushFromHex(t.FgMuted),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            authCenter.Children.Add(_authRetryBtn);

            _authOverlay.Child = authCenter;

            var hostGrid = new Grid();
            hostGrid.Children.Add(rootGrid);
            hostGrid.Children.Add(_authOverlay);

            rootBorder.Child = hostGrid;
            Content = rootBorder;
        }

        private Border MakeInteractiveCard(out Border iconBox, out TextBlock iconText, string glyph, string accentHex, out TextBlock titleTb, out TextBlock subTb, UIElement extraBottom)
        {
            TextBlock unusedVal;
            return MakeInteractiveCard(out iconBox, out iconText, glyph, accentHex, out titleTb, out subTb, extraBottom, out unusedVal, false);
        }

        private Border MakeInteractiveCard(out Border iconBox, out TextBlock iconText, string glyph, string accentHex, out TextBlock titleTb, out TextBlock subTb, UIElement extraBottom, out TextBlock rightValueTb, bool showRightValue = true)
        {
            var t = _theme ?? ThemeManager.Resolve("system", true);
            var card = new Border
            {
                Background = BrushFromHex(t.CardBg),
                BorderBrush = BrushFromHex(t.CardBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 9, 10, 9),
                Margin = new Thickness(0, 0, 0, 7),
                Cursor = Cursors.Hand
            };
            AttachHover(card, t.CardBg, t.CardHover);
            card.MouseLeftButtonUp += (s, e) => OpenDashboard();

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var accent = (Color)ColorConverter.ConvertFromString(accentHex);
            iconBox = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(t.IsLight ? (byte)28 : (byte)36, accent.R, accent.G, accent.B)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            iconText = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15,
                Foreground = new SolidColorBrush(accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            iconBox.Child = iconText;

            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleTb = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = BrushFromHex(t.FgMain), TextTrimming = TextTrimming.CharacterEllipsis };
            subTb = new TextBlock { FontSize = 11.5, Foreground = BrushFromHex(t.FgMuted), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };

            rightValueTb = null;
            if (showRightValue)
            {
                var topRow = new Grid();
                topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                textCol.Children.Add(titleTb);
                textCol.Children.Add(subTb);

                rightValueTb = new TextBlock
                {
                    Text = "",
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = BrushFromHex(t.FgMain),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 2, 0)
                };

                Grid.SetColumn(textCol, 0);
                Grid.SetColumn(rightValueTb, 1);
                topRow.Children.Add(textCol);
                topRow.Children.Add(rightValueTb);
                right.Children.Add(topRow);
            }
            else
            {
                right.Children.Add(titleTb);
                right.Children.Add(subTb);
            }

            if (extraBottom != null) right.Children.Add(extraBottom);

            Grid.SetColumn(iconBox, 0);
            Grid.SetColumn(right, 1);
            g.Children.Add(iconBox);
            g.Children.Add(right);

            card.Child = g;
            return card;
        }

        private StackPanel MakeKpiCol(int col, string label, out TextBlock valTb, string valHex)
        {
            var t = _theme ?? ThemeManager.Resolve("system", true);
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
            valTb = new TextBlock { Text = "-", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = BrushFromHex(valHex) };
            sp.Children.Add(valTb);
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = BrushFromHex(t.FgMuted), Margin = new Thickness(0, 1, 0, 0) });
            Grid.SetColumn(sp, col);
            return sp;
        }

        private static void AttachHover(Border b, string normalHex, string hoverHex)
        {
            var normal = BrushFromHex(normalHex);
            var hover = BrushFromHex(hoverHex);
            b.MouseEnter += (s, e) => b.Background = hover;
            b.MouseLeave += (s, e) => b.Background = normal;
        }

        private PanelConfig LoadConfig()
        {
            var cfg = new PanelConfig();
            try
            {
                string path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
                if (!File.Exists(path)) return cfg;
                var ser = new JavaScriptSerializer();
                var dict = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                if (dict != null)
                {
                    string ru = JStr(dict, "router_url", "");
                    if (string.IsNullOrEmpty(ru))
                    {
                        string du = JStr(dict, "dashboard_url", "");
                        if (!string.IsNullOrEmpty(du))
                        {
                            try { var uri = new Uri(du); ru = uri.GetLeftPart(UriPartial.Authority); } catch { }
                        }
                    }
                    if (!string.IsNullOrEmpty(ru)) cfg.RouterUrl = ru;
                    cfg.Token = JStr(dict, "token", "").Trim();
                    int ps = JInt(dict, "poll_seconds", 10);
                    if (ps >= 3 && ps <= 300) cfg.PollSeconds = ps;
                    cfg.Theme = ThemeManager.NormalizeId(JStr(dict, "theme", "system"));
                    cfg.CenterStart = JBool(dict, "center_start", true);
                    cfg.UpdateCheckMinutes = PanelConfig.NormalizeUpdateCheckMinutes(JInt(dict, "update_check_minutes", 180));
                    cfg.NotifyEnabled = JBool(dict, "notify_enabled", true);
                    cfg.NotifyGrid = JBool(dict, "notify_grid", true);
                    cfg.NotifyBattery = JBool(dict, "notify_battery", true);
                    cfg.NotifyStationStuck = JBool(dict, "notify_station_stuck", true);
                    cfg.NotifyInternet = JBool(dict, "notify_internet", true);
                    cfg.NotifyUpdates = JBool(dict, "notify_updates", true);
                    string hn = JStr(dict, "home_name", "").Trim();
                    string sn = JStr(dict, "station_name", "").Trim();
                    string i1 = JStr(dict, "isp1_name", "").Trim();
                    string i2 = JStr(dict, "isp2_name", "").Trim();
                    string lt = JStr(dict, "lte_name", "").Trim();
                    if (!string.IsNullOrEmpty(hn)) cfg.HomeName = hn;
                    if (!string.IsNullOrEmpty(sn)) cfg.StationName = sn;
                    if (!string.IsNullOrEmpty(i1)) cfg.Isp1Name = i1;
                    if (!string.IsNullOrEmpty(i2)) cfg.Isp2Name = i2;
                    if (!string.IsNullOrEmpty(lt)) cfg.LteName = lt;
                }
            }
            catch (Exception ex) { EntryPoint.Trace("LoadConfig EX: " + ex.Message); }
            return cfg;
        }

        private void SaveConfig(PanelConfig cfg)
        {
            try
            {
                string path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
                var ser = new JavaScriptSerializer();
                var obj = new Dictionary<string, object>
                {
                    { "router_url", cfg.GetBaseUrl() },
                    { "token", cfg.Token ?? "" },
                    { "poll_seconds", Math.Max(3, Math.Min(300, cfg.PollSeconds)) },
                    { "theme", ThemeManager.NormalizeId(cfg.Theme) },
                    { "center_start", cfg.CenterStart },
                    { "update_check_minutes", PanelConfig.NormalizeUpdateCheckMinutes(cfg.UpdateCheckMinutes) },
                    { "notify_enabled", cfg.NotifyEnabled },
                    { "notify_grid", cfg.NotifyGrid },
                    { "notify_battery", cfg.NotifyBattery },
                    { "notify_station_stuck", cfg.NotifyStationStuck },
                    { "notify_internet", cfg.NotifyInternet },
                    { "notify_updates", cfg.NotifyUpdates },
                    { "home_name", cfg.HomeName ?? "Умный дом" },
                    { "station_name", cfg.StationName ?? "АКБ" },
                    { "isp1_name", cfg.Isp1Name ?? "WAN 1" },
                    { "isp2_name", cfg.Isp2Name ?? "WAN 2" },
                    { "lte_name", cfg.LteName ?? "LTE" }
                };
                File.WriteAllText(path, ser.Serialize(obj), new UTF8Encoding(false));
            }
            catch (Exception ex) { EntryPoint.Trace("SaveConfig EX: " + ex.Message); }
        }

        private void RunAfterStartDismissed(bool dismissedStart, Action action)
        {
            if (!dismissedStart)
            {
                action();
                return;
            }
            int waited = 0;
            var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            poll.Tick += (s, e) =>
            {
                waited += 30;
                if (!Native.IsStartMenuForeground() || waited >= 270)
                {
                    poll.Stop();
                    var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                    settle.Tick += (s2, e2) => { settle.Stop(); action(); };
                    settle.Start();
                }
            };
            poll.Start();
        }

        private static void EnsureWindowForeground(Window win)
        {
            if (win == null) return;
            try
            {
                if (win.WindowState == WindowState.Minimized)
                    win.WindowState = WindowState.Normal;
                win.Topmost = true;
                if (!win.IsVisible) win.Show();
                var hwnd = new WindowInteropHelper(win).Handle;
                if (hwnd != IntPtr.Zero) Native.ForceForegroundWindow(hwnd);
                win.Activate();

                var release = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
                release.Tick += (s, e) =>
                {
                    release.Stop();
                    try
                    {
                        if (!win.IsLoaded) return;
                        win.Topmost = false;
                        var h2 = new WindowInteropHelper(win).Handle;
                        if (h2 != IntPtr.Zero) Native.ForceForegroundWindow(h2);
                        win.Activate();
                    }
                    catch { }
                };
                release.Start();
            }
            catch { }
        }

        private void OpenSettings()
        {
            bool dismissedStart = Native.DismissStartMenuIfOpen();
            _isPinnedStandalone = false;
            HidePanel(true);

            Action showAndFocus = () =>
            {
                try
                {
                    if (_settingsWin != null)
                    {
                        EnsureWindowForeground(_settingsWin);
                        return;
                    }
                }
                catch { _settingsWin = null; }

                _settingsWin = new SettingsWindow(
                    _config,
                    _latestUpdate,
                    newCfg =>
                    {
                        bool needRefresh =
                            !string.Equals(_config.GetBaseUrl(), newCfg.GetBaseUrl(), StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(_config.Token ?? "", newCfg.Token ?? "", StringComparison.Ordinal);
                        int prevUpdateMins = PanelConfig.NormalizeUpdateCheckMinutes(_config.UpdateCheckMinutes);

                        _config = newCfg;
                        SaveConfig(_config);
                        ApplyTheme(_config.Theme);
                        if (_config.CenterStart) EnsureStartMenuShift();
                        else RestoreStartMenuShift();

                        int pollSec = Math.Max(3, Math.Min(300, _config.PollSeconds));
                        if (_dataTimer != null) _dataTimer.Interval = TimeSpan.FromSeconds(pollSec);

                        int newUpdateMins = PanelConfig.NormalizeUpdateCheckMinutes(_config.UpdateCheckMinutes);
                        if (newUpdateMins != prevUpdateMins)
                        {
                            ConfigureUpdateTimer(false);
                            if (prevUpdateMins == 0 && newUpdateMins > 0)
                                TriggerUpdateCheck();
                        }

                        if (needRefresh)
                        {
                            _hasLiveData = false;
                            _lastSuccessUtc = DateTime.MinValue;
                            _notifyBaselineReady = false;
                            _lowBatAlertLevel = 0;
                            if (string.IsNullOrEmpty(_config.Token))
                            {
                                _data = LoadInitialPlaceholder();
                                ApplyData(_data);
                            }
                            else
                            {
                                TriggerRefresh(true);
                            }
                        }
                    },
                    customBase => OpenDashboard(customBase, false),
                    previewThemeId => ApplyTheme(previewThemeId),
                    updRes =>
                    {
                        if (updRes != null && updRes.Success)
                        {
                            _latestUpdate = updRes;
                            UpdateSettingsBadgeVisual();
                        }
                    },
                    () =>
                    {
                        CleanupTray();
                        Application.Current.Shutdown();
                    }
                );
                _settingsWin.Closed += (s, e) => { _settingsWin = null; };
                EnsureWindowForeground(_settingsWin);
            };

            RunAfterStartDismissed(dismissedStart, showAndFocus);
        }

        private DashboardData LoadInitialPlaceholder()
        {
            bool missing = string.IsNullOrEmpty(_config.Token);
            var d = new DashboardData
            {
                IsDemo = false,
                Auth = missing ? AuthState.MissingToken : AuthState.Ok,
                RouterOnline = false,
                PowerOnline = false,
                HomeName = _config.HomeName,
                StationName = _config.StationName,
                Isp1Name = _config.Isp1Name,
                Isp2Name = _config.Isp2Name,
                LteName = _config.LteName,
                UpdatedAt = "",
                ErrorNote = missing ? "Токен не настроен" : "Подключение к роутеру...",
                GridOn = true,
                GridV = 0,
                GridSubtitle = "Ожидание данных...",
                Soc = 0,
                PowerSubtitle = "Ожидание данных...",
                WanName = "...",
                WanColorHex = "#A1A1AA",
                WanDetail = "Ожидание данных с " + _config.GetBaseUrl(),
                HasTodayStats = false,
                PctDown = 100.0
            };
            d.Events.Add(new EventItem { Time = DateTime.Now.ToString("HH:mm"), Text = d.ErrorNote, ColorHex = "#A1A1AA" });
            return d;
        }

        private void TriggerRefresh(bool userInitiated)
        {
            if (string.IsNullOrEmpty(_config.Token))
            {
                _hasLiveData = false;
                _data = LoadInitialPlaceholder();
                ApplyData(_data);
                return;
            }
            if (Interlocked.CompareExchange(ref _fetchInFlight, 1, 0) != 0)
                return;

            if (userInitiated && _lblSubStatus != null)
                _lblSubStatus.Text = "Обновление...";

            string apiUrl = _config.GetApiUrl();
            string token = _config.Token;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                DashboardData fresh = null;
                bool isUnauthorized = false;
                string err = null;
                try
                {
                    string json = FetchRawJson(apiUrl, token, out isUnauthorized);
                    if (!isUnauthorized && !string.IsNullOrEmpty(json))
                        fresh = ParseApiJson(json);
                }
                catch (Exception ex)
                {
                    err = ex.Message;
                }
                finally
                {
                    Interlocked.Exchange(ref _fetchInFlight, 0);
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (isUnauthorized)
                    {
                        _hasLiveData = false;
                        _data = new DashboardData
                        {
                            Auth = AuthState.InvalidToken,
                            RouterOnline = true,
                            PowerOnline = false,
                            HomeName = _config.HomeName,
                            StationName = _config.StationName,
                            Isp1Name = _config.Isp1Name,
                            Isp2Name = _config.Isp2Name,
                            LteName = _config.LteName,
                            ErrorNote = "Токен недействителен (401)"
                        };
                        ApplyData(_data);
                    }
                    else if (fresh != null)
                    {
                        fresh.Auth = AuthState.Ok;
                        _hasLiveData = true;
                        _lastSuccessUtc = DateTime.UtcNow;
                        bool metaChanged =
                            !string.Equals(_config.HomeName, fresh.HomeName, StringComparison.Ordinal) ||
                            !string.Equals(_config.StationName, fresh.StationName, StringComparison.Ordinal) ||
                            !string.Equals(_config.Isp1Name, fresh.Isp1Name, StringComparison.Ordinal) ||
                            !string.Equals(_config.Isp2Name, fresh.Isp2Name, StringComparison.Ordinal) ||
                            !string.Equals(_config.LteName, fresh.LteName, StringComparison.Ordinal);
                        if (metaChanged)
                        {
                            _config.HomeName = fresh.HomeName;
                            _config.StationName = fresh.StationName;
                            _config.Isp1Name = fresh.Isp1Name;
                            _config.Isp2Name = fresh.Isp2Name;
                            _config.LteName = fresh.LteName;
                            SaveConfig(_config);
                        }
                        ProcessTelemetryNotifications(fresh);
                        _data = fresh;
                        ApplyData(_data);
                    }
                    else
                    {
                        if (_hasLiveData && _data != null && _data.Auth == AuthState.Ok)
                        {
                            _data.RouterOnline = false;
                            _data.ErrorNote = "Нет связи · последн. " + _data.UpdatedAt;
                            ApplyData(_data);
                        }
                        else
                        {
                            var off = new DashboardData
                            {
                                Auth = AuthState.Ok,
                                RouterOnline = false,
                                PowerOnline = false,
                                HomeName = _config.HomeName,
                                StationName = _config.StationName,
                                Isp1Name = _config.Isp1Name,
                                Isp2Name = _config.Isp2Name,
                                LteName = _config.LteName,
                                ErrorNote = "Нет связи с роутером",
                                GridOn = true,
                                GridSubtitle = _config.GetBaseUrl() + " недоступен",
                                PowerSubtitle = "Нет связи с роутером",
                                WanName = "Нет связи",
                                WanColorHex = "#A1A1AA",
                                WanDetail = "Проверьте подключение к домашней сети",
                                HasTodayStats = false,
                                PctDown = 100.0
                            };
                            off.Events.Add(new EventItem
                            {
                                Time = DateTime.Now.ToString("HH:mm:ss"),
                                Text = "Роутер недоступен" + (string.IsNullOrEmpty(err) ? "" : " (" + ShortErr(err) + ")"),
                                ColorHex = "#A1A1AA"
                            });
                            _data = off;
                            ApplyData(_data);
                        }
                    }
                }));
            });
        }

        private static string ShortErr(string err)
        {
            if (string.IsNullOrEmpty(err)) return "";
            if (err.IndexOf("401", StringComparison.OrdinalIgnoreCase) >= 0) return "401 токен";
            if (err.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 || err.IndexOf("время ожидания", StringComparison.OrdinalIgnoreCase) >= 0) return "таймаут";
            return err.Length > 36 ? err.Substring(0, 36) : err;
        }

        internal static string FetchRawJson(string url, string token, out bool isUnauthorized)
        {
            isUnauthorized = false;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 3500;
            req.ReadWriteTimeout = 3500;
            req.Proxy = null;
            req.KeepAlive = false;
            req.Headers.Add("Cookie", "panel_token=" + token);

            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                var hresp = wex.Response as HttpWebResponse;
                if (hresp != null && hresp.StatusCode == HttpStatusCode.Unauthorized)
                {
                    isUnauthorized = true;
                    return null;
                }
                throw;
            }
        }

        private static Dictionary<string, object> JDict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }

        private static string JStr(Dictionary<string, object> d, string key, string defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            return Convert.ToString(d[key], System.Globalization.CultureInfo.InvariantCulture);
        }

        private static bool JBool(Dictionary<string, object> d, string key, bool defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            try { return Convert.ToBoolean(d[key]); } catch { return defVal; }
        }

        private static double JDbl(Dictionary<string, object> d, string key, double defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            try { return Convert.ToDouble(d[key], System.Globalization.CultureInfo.InvariantCulture); } catch { return defVal; }
        }

        private static int JInt(Dictionary<string, object> d, string key, int defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            try { return (int)Math.Round(Convert.ToDouble(d[key], System.Globalization.CultureInfo.InvariantCulture)); } catch { return defVal; }
        }

        private static long JLong(Dictionary<string, object> d, string key, long defVal)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return defVal;
            try { return Convert.ToInt64(d[key], System.Globalization.CultureInfo.InvariantCulture); } catch { return defVal; }
        }

        private static string FormatDurationMin(int mins)
        {
            if (mins <= 0) return "";
            if (mins < 60) return mins + " мин";
            int h = mins / 60;
            int m = mins % 60;
            return m > 0 ? string.Format("{0} ч {1} мин", h, m) : (h + " ч");
        }

        private static string FormatUnixTime(long ts)
        {
            if (ts <= 0) return "";
            var dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(ts).ToLocalTime();
            var today = DateTime.Today;
            if (dt.Date == today) return "Сегодня, " + dt.ToString("HH:mm");
            if (dt.Date == today.AddDays(-1)) return "Вчера, " + dt.ToString("HH:mm");
            return dt.ToString("dd.MM, HH:mm");
        }

        private static List<TimelineSegment> ParseSegments(Dictionary<string, object> st, string key)
        {
            var list = new List<TimelineSegment>();
            if (st == null || !st.ContainsKey(key) || !(st[key] is IEnumerable)) return list;
            foreach (var raw in (IEnumerable)st[key])
            {
                var arr = raw as IEnumerable;
                if (arr == null) continue;
                var items = new List<object>();
                foreach (var x in arr) items.Add(x);
                if (items.Count < 3) continue;
                try
                {
                    int fromS = Convert.ToInt32(items[0], System.Globalization.CultureInfo.InvariantCulture);
                    int toS = Convert.ToInt32(items[1], System.Globalization.CultureInfo.InvariantCulture);
                    string state = Convert.ToString(items[2], System.Globalization.CultureInfo.InvariantCulture) ?? "";
                    if (toS > fromS)
                        list.Add(new TimelineSegment { FromSec = Math.Max(0, fromS), ToSec = Math.Min(86400, toS), State = state });
                }
                catch { }
            }
            return list;
        }

        private static string FormatDayClock(int secOfDay)
        {
            if (secOfDay < 0) secOfDay = 0;
            if (secOfDay >= 86400) return "24:00";
            int h = secOfDay / 3600;
            int m = (secOfDay % 3600) / 60;
            return string.Format("{0:00}:{1:00}", h, m);
        }

        private static string FormatCompactDurSec(int sec)
        {
            if (sec < 60) return sec > 0 ? "<1м" : "0м";
            int mins = (sec + 30) / 60;
            if (mins < 60) return mins + "м";
            int h = mins / 60;
            int m = mins % 60;
            return m > 0 ? string.Format("{0}ч {1}м", h, m) : (h + "ч");
        }

        private static void RenderTimeline24h(Grid targetGrid, List<TimelineSegment> segs, Func<string, string> colorResolver, Func<string, bool> isAlert)
        {
            if (targetGrid == null) return;
            targetGrid.Children.Clear();
            targetGrid.ColumnDefinitions.Clear();

            if (segs == null || segs.Count == 0) return;

            int cursor = 0;
            int colIdx = 0;
            foreach (var seg in segs)
            {
                int from = Math.Max(cursor, Math.Max(0, seg.FromSec));
                int to = Math.Min(86400, seg.ToSec);
                if (to <= from) continue;

                if (from > cursor)
                {
                    targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(from - cursor, GridUnitType.Star) });
                    colIdx++;
                }

                var cd = new ColumnDefinition { Width = new GridLength(to - from, GridUnitType.Star) };
                if (isAlert != null && isAlert(seg.State))
                    cd.MinWidth = 2.0;
                targetGrid.ColumnDefinitions.Add(cd);

                var b = new Border { Background = BrushFromHex(colorResolver(seg.State)) };
                Grid.SetColumn(b, colIdx);
                targetGrid.Children.Add(b);

                colIdx++;
                cursor = to;
            }

            if (cursor < 86400)
            {
                targetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86400 - cursor, GridUnitType.Star) });
            }
        }

        private DashboardData ParseApiJson(string json)
        {
            var ser = new JavaScriptSerializer();
            var root = ser.Deserialize<Dictionary<string, object>>(json);
            if (root == null || !JBool(root, "ok", false))
                throw new Exception("Некорректный ответ API");

            var meta = JDict(root, "meta");
            var pw = JDict(root, "power");
            var st = JDict(root, "stats_today");

            string homeName = JStr(meta, "home_name", _config != null ? _config.HomeName : "Умный дом").Trim();
            string stationName = JStr(meta, "station_name", _config != null ? _config.StationName : "АКБ").Trim();
            string isp1Name = JStr(meta, "isp1_name", _config != null ? _config.Isp1Name : "WAN 1").Trim();
            string isp2Name = JStr(meta, "isp2_name", _config != null ? _config.Isp2Name : "WAN 2").Trim();
            string lteName = JStr(meta, "lte_name", _config != null ? _config.LteName : "LTE").Trim();
            if (string.IsNullOrEmpty(homeName)) homeName = "Умный дом";
            if (string.IsNullOrEmpty(stationName)) stationName = "АКБ";
            if (string.IsNullOrEmpty(isp1Name)) isp1Name = "WAN 1";
            if (string.IsNullOrEmpty(isp2Name)) isp2Name = "WAN 2";
            if (string.IsNullOrEmpty(lteName)) lteName = "LTE";

            var d = new DashboardData
            {
                IsDemo = false,
                RouterOnline = true,
                PowerOnline = JBool(pw, "online", false),
                HomeName = homeName,
                StationName = stationName,
                Isp1Name = isp1Name,
                Isp2Name = isp2Name,
                LteName = lteName,
                UpdatedAt = DateTime.Now.ToString("HH:mm:ss"),
                Uptime = JStr(root, "uptime", "")
            };

            // Power station & 220V
            int soc = JInt(pw, "soc", 0);
            int soh = JInt(pw, "soh", 0);
            int batW = JInt(pw, "bat_w", 0);
            int batStatus = JInt(pw, "bat_status", 0);
            int acOutW = JInt(pw, "ac_out_w", 0);
            int gridW = JInt(pw, "grid_w", 0);
            int invW = JInt(pw, "inv_w", 0);
            bool pwrStuck = JBool(pw, "stuck", false);
            int estMin = JInt(pw, "est_min", 0);
            bool gridOn = JBool(pw, "grid_present", true);
            double gridV = JDbl(pw, "grid_v", 0.0);
            double gridHz = JDbl(pw, "grid_hz", 50.0);

            d.GridOn = gridOn;
            d.GridV = (int)Math.Round(gridV);
            d.GridW = gridW;
            d.InvW = invW;
            d.PowerStuck = d.PowerOnline && pwrStuck;
            d.Soc = Math.Max(0, Math.Min(100, soc));

            bool hasStats = JBool(st, "has_data", false);
            d.HasTodayStats = hasStats;
            double gvMin = JDbl(st, "gv_min", 0.0);
            double gvMax = JDbl(st, "gv_max", 0.0);

            if (!d.PowerOnline)
            {
                d.GridSubtitle = "Нет связи со станцией";
                d.PowerSubtitle = "Нет связи";
                d.BatCharging = false;
            }
            else
            {
                if (gridOn)
                {
                    if (hasStats && gvMin > 50 && gvMax > 50)
                        d.GridSubtitle = string.Format("{0:0}–{1:0} В · {2:0.#} Гц", gvMin, gvMax, gridHz);
                    else
                        d.GridSubtitle = string.Format("{0:0.#} Гц", gridHz);
                }
                else
                {
                    d.GridSubtitle = "Резервное питание";
                }

                string estStr = FormatDurationMin(estMin);
                if (!gridOn || batStatus == 2 || batW < -15)
                {
                    d.BatCharging = false;
                    int disW = (acOutW > 0) ? acOutW : Math.Abs(batW);
                    d.PowerSubtitle = disW > 0 ? string.Format("↓ {0} Вт", disW) : "От АКБ";
                    if (!string.IsNullOrEmpty(estStr)) d.PowerSubtitle += " · ~" + estStr;
                }
                else if (batStatus == 1 || batW > 20)
                {
                    d.BatCharging = true;
                    d.PowerSubtitle = string.Format("↑ {0} Вт", batW);
                    if (!string.IsNullOrEmpty(estStr)) d.PowerSubtitle += " · ~" + estStr;
                }
                else if (d.PowerStuck)
                {
                    d.BatCharging = false;
                    d.PowerSubtitle = string.Format("⚠ Зависание Standby · {0} Вт", gridW);
                }
                else if (d.Soc >= 99)
                {
                    d.BatCharging = false;
                    d.PowerSubtitle = acOutW > 10
                        ? string.Format("Ожидание · {0} Вт", acOutW)
                        : (soh > 0 ? string.Format("Ожидание · SOH {0}%", soh) : "Заряжена");
                }
                else
                {
                    d.BatCharging = false;
                    d.PowerSubtitle = acOutW > 0
                        ? string.Format("Ожидание · {0} Вт", acOutW)
                        : (soh > 0 ? string.Format("Ожидание · SOH {0}%", soh) : "Ожидание");
                }
            }

            // Network / Failover
            string scenario = JStr(root, "scenario", "3");
            string activeIsp = JStr(root, "active_isp", "");
            string wan = JStr(root, "wan", "offline");
            string wwan = JStr(root, "wwan", "offline");
            d.WanOnline = (wan == "online") || (scenario == "1");
            d.WwanOnline = (wwan == "online") || (scenario == "2");
            string lteNote = d.WwanOnline ? (lteName + " готов") : (lteName + " оффлайн");

            if (scenario == "1")
            {
                if (activeIsp == "isp2")
                {
                    d.ActiveIspKey = "isp2";
                    d.WanName = isp2Name;
                    d.WanColorHex = "#FBBF24";
                    d.WanDetail = "Резервный WAN · " + lteNote;
                }
                else if (activeIsp == "isp1")
                {
                    d.ActiveIspKey = "isp1";
                    d.WanName = isp1Name;
                    d.WanColorHex = "#34D399";
                    d.WanDetail = "Основной WAN · " + lteNote;
                }
                else
                {
                    d.ActiveIspKey = "isp1";
                    d.WanName = "WAN";
                    d.WanColorHex = "#34D399";
                    d.WanDetail = "Проводной канал · " + lteNote;
                }
            }
            else if (scenario == "2")
            {
                d.ActiveIspKey = "lte";
                d.WanName = lteName;
                d.WanColorHex = "#60A5FA";
                d.WanDetail = "Резервный " + lteName + " · WAN оффлайн";
            }
            else
            {
                d.ActiveIspKey = "offline";
                d.WanName = "Оффлайн";
                d.WanColorHex = "#F87171";
                d.WanDetail = "WAN и " + lteName + " недоступны";
            }

            // Today stats & 24h timeline segments
            int nowSecFallback = (int)DateTime.Now.TimeOfDay.TotalSeconds;
            d.DayNowSec = Math.Max(0, Math.Min(86400, nowSecFallback));

            if (hasStats)
            {
                d.TodayUptimePct = JDbl(st, "grid_uptime_pct", 100.0);
                d.TodayMinSoc = JInt(st, "min_soc", d.Soc);
                d.TodayOutages = JInt(st, "outage_count", 0);
                d.TodayGridOffSec = JInt(st, "grid_off_sec", 0);
                int apiNowSec = JInt(st, "day_now_sec", -1);
                if (apiNowSec >= 0 && apiNowSec <= 86400) d.DayNowSec = apiNowSec;
                d.GridSegments = ParseSegments(st, "grid_segments");
                d.NetSegments = ParseSegments(st, "net_segments");
                d.PctIsp1 = JDbl(st, "isp1_pct", 0.0);
                d.PctIsp2 = JDbl(st, "isp2_pct", 0.0);
                d.PctLte = JDbl(st, "lte_pct", 0.0);
                d.PctDown = JDbl(st, "offline_pct", 0.0);
                if (d.PctIsp1 + d.PctIsp2 + d.PctLte + d.PctDown <= 0.01)
                {
                    if (d.ActiveIspKey == "isp1") d.PctIsp1 = 100.0;
                    else if (d.ActiveIspKey == "isp2") d.PctIsp2 = 100.0;
                    else if (d.ActiveIspKey == "lte") d.PctLte = 100.0;
                    else d.PctDown = 100.0;
                }
            }
            else
            {
                if (d.ActiveIspKey == "isp1") d.PctIsp1 = 100.0;
                else if (d.ActiveIspKey == "isp2") d.PctIsp2 = 100.0;
                else if (d.ActiveIspKey == "lte") d.PctLte = 100.0;
                else d.PctDown = 100.0;
            }

            // Recent events from router JSONL
            if (root.ContainsKey("recent_events") && root["recent_events"] is IEnumerable)
            {
                foreach (var obj in (IEnumerable)root["recent_events"])
                {
                    var ev = obj as Dictionary<string, object>;
                    if (ev == null) continue;
                    string t = JStr(ev, "t", "");
                    long ts = JLong(ev, "ts", 0);
                    string timeStr = FormatUnixTime(ts);

                    if (t == "grid")
                    {
                        int v = JInt(ev, "v", 1);
                        int evSoc = JInt(ev, "soc", 0);
                        double evGv = JDbl(ev, "gv", 0.0);
                        if (v == 1)
                        {
                            string txt = evGv > 50
                                ? string.Format("Сеть 220В восстановлена ({0:0} В)", evGv)
                                : "Сеть 220В восстановлена";
                            d.Events.Add(new EventItem { Time = timeStr, Text = txt, ColorHex = "#34D399" });
                        }
                        else
                        {
                            string txt = evSoc > 0
                                ? string.Format("Отключение 220В (АКБ {0}%)", evSoc)
                                : "Отключение 220В";
                            d.Events.Add(new EventItem { Time = timeStr, Text = txt, ColorHex = "#F87171" });
                        }
                    }
                    else if (t == "net")
                    {
                        string v = JStr(ev, "v", "");
                        if (v == "isp1") d.Events.Add(new EventItem { Time = timeStr, Text = "Интернет: " + isp1Name + " (основной)", ColorHex = "#34D399" });
                        else if (v == "isp2") d.Events.Add(new EventItem { Time = timeStr, Text = "Интернет: " + isp2Name + " (резервный)", ColorHex = "#FBBF24" });
                        else if (v == "lte") d.Events.Add(new EventItem { Time = timeStr, Text = "Интернет: переход на " + lteName, ColorHex = "#60A5FA" });
                        else if (v == "offline") d.Events.Add(new EventItem { Time = timeStr, Text = "Интернет пропал (оффлайн)", ColorHex = "#F87171" });
                    }
                    else if (t == "boot")
                    {
                        d.Events.Add(new EventItem { Time = timeStr, Text = "Перезагрузка OpenWrt роутера", ColorHex = "#A1A1AA" });
                    }
                }
            }

            // If no outage/failover events logged yet, show live summary items
            if (d.Events.Count == 0)
            {
                if (d.PowerOnline)
                {
                    d.Events.Add(new EventItem
                    {
                        Time = "",
                        Text = d.GridOn ? string.Format("Сеть 220В стабильна ({0} В)", d.GridV) : "Отключение 220В — работа от АКБ",
                        ColorHex = d.GridOn ? "#34D399" : "#F87171"
                    });
                }
                d.Events.Add(new EventItem
                {
                    Time = "",
                    Text = "Интернет: " + d.WanName + " (" + d.WanDetail + ")",
                    ColorHex = d.WanColorHex
                });
                if (!string.IsNullOrEmpty(d.Uptime))
                {
                    string routerHost = "router";
                    try { routerHost = new Uri(_config.GetBaseUrl()).Host; } catch { }
                    d.Events.Add(new EventItem
                    {
                        Time = "OpenWrt · " + routerHost,
                        Text = "Аптайм роутера: " + d.Uptime,
                        ColorHex = "#A1A1AA"
                    });
                }
            }

            return d;
        }

        private void ApplyData(DashboardData d)
        {
            var t = _theme ?? ThemeManager.Resolve("system", true);

            if (d.Auth != AuthState.Ok)
            {
                _mainContentGrid.Visibility = Visibility.Collapsed;
                _authOverlay.Visibility = Visibility.Visible;

                if (d.Auth == AuthState.MissingToken)
                {
                    _authIconGlyph.Text = "\uE8D7";
                    _authIconGlyph.Foreground = BrushFromHex(t.SemAmber);
                    _authIconBadge.Background = BrushFromHex(t.IsLight ? "#1CB45309" : "#24FBBF24");
                    _authIconBadge.BorderBrush = BrushFromHex(t.IsLight ? "#44B45309" : "#66FBBF24");
                    _authTitle.Text = "Токен не настроен";
                    _authDesc.Text = "Для получения данных с роутера выпустите токен в веб-дашборде (🔑 Токены) и укажите его в настройках панели.";
                    _authPrimaryBtnText.Text = "Указать токен";
                    _authRetryBtn.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _authIconGlyph.Text = "\uE72E";
                    _authIconGlyph.Foreground = BrushFromHex(t.SemRed);
                    _authIconBadge.Background = BrushFromHex(t.IsLight ? "#1CDC2626" : "#24F87171");
                    _authIconBadge.BorderBrush = BrushFromHex(t.IsLight ? "#44DC2626" : "#66F87171");
                    _authTitle.Text = "Токен недействителен";
                    _authDesc.Text = "Роутер отклонил токен (HTTP 401). Возможно, он был отозван или введён с ошибкой. Укажите действующий токен в настройках.";
                    _authPrimaryBtnText.Text = "Изменить токен";
                    _authRetryBtn.Visibility = Visibility.Visible;
                }

                UpdateTrayIcon(d);
                return;
            }

            string homeTitle = !string.IsNullOrEmpty(d.HomeName) ? d.HomeName : (_config != null ? _config.HomeName : "Умный дом");
            Title = homeTitle;
            if (_lblHeaderTitle != null) _lblHeaderTitle.Text = homeTitle;

            _authOverlay.Visibility = Visibility.Collapsed;
            _mainContentGrid.Visibility = Visibility.Visible;

            string gridAccent;
            if (!d.RouterOnline && !_hasLiveData) gridAccent = t.FgMuted;
            else if (!d.PowerOnline) gridAccent = t.SemAmber;
            else gridAccent = d.GridOn ? t.SemGreen : t.SemRed;

            var gridColor = (Color)ColorConverter.ConvertFromString(gridAccent);

            // Header badge ring follows active theme accent when healthy, or warning/error color on outage
            string ringHex = (d.RouterOnline && d.PowerOnline && d.GridOn) ? t.AccentHex : gridAccent;
            var ringColor = (Color)ColorConverter.ConvertFromString(ringHex);

            _headerDot.Fill = new SolidColorBrush(gridColor);
            _headerBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(165, ringColor.R, ringColor.G, ringColor.B));
            _voltPillDot.Fill = new SolidColorBrush(gridColor);
            _lblVoltPill.Text = !d.PowerOnline ? "—" : (d.GridOn ? (d.GridV + " В") : "Нет 220В");

            var socHex = !d.PowerOnline ? t.FgMuted : (d.Soc <= 20 ? t.SemRed : (d.Soc <= 45 ? t.SemAmber : t.SemGreen));
            _battMiniFill.Background = BrushFromHex(socHex);
            _battMiniFill.Width = d.PowerOnline ? Math.Max(2, Math.Round(13.0 * d.Soc / 100.0)) : 0;
            _lblSocPill.Text = d.PowerOnline ? (d.Soc + " %") : "—";

            _wanPillDot.Fill = BrushFromHex(MapSemanticColor(d.WanColorHex));
            _lblWanPill.Text = d.WanName;

            if (!string.IsNullOrEmpty(d.ErrorNote))
                _lblSubStatus.Text = d.ErrorNote;
            else
                _lblSubStatus.Text = "Обновлено в " + d.UpdatedAt;

            _icGridBorder.Background = new SolidColorBrush(Color.FromArgb(t.IsLight ? (byte)28 : (byte)36, gridColor.R, gridColor.G, gridColor.B));
            _icGridTxt.Foreground = new SolidColorBrush(gridColor);
            _lblGridTitle.Text = !d.PowerOnline
                ? "Сеть"
                : (d.GridOn ? "Сеть" : "Нет сети");
            _lblGridSub.Text = d.GridSubtitle;
            if (_lblGridValue != null)
            {
                if (!d.PowerOnline)
                {
                    _lblGridValue.Text = "—";
                    _lblGridValue.Foreground = BrushFromHex(t.FgMuted);
                }
                else if (d.GridOn)
                {
                    _lblGridValue.Text = d.GridV + " В";
                    _lblGridValue.Foreground = BrushFromHex(t.FgMain);
                }
                else
                {
                    _lblGridValue.Text = "0 В";
                    _lblGridValue.Foreground = BrushFromHex(t.SemRed);
                }
            }

            var socColor = (Color)ColorConverter.ConvertFromString(socHex);
            if (_icBattBorder != null && _icBattTxt != null)
            {
                _icBattBorder.Background = new SolidColorBrush(Color.FromArgb(t.IsLight ? (byte)28 : (byte)36, socColor.R, socColor.G, socColor.B));
                _icBattTxt.Foreground = new SolidColorBrush(socColor);
                _icBattTxt.Text = (d.PowerOnline && d.BatCharging) ? "\uEA93" : "\uE83F";
            }
            _lblBattTitle.Text = !string.IsNullOrEmpty(d.StationName) ? d.StationName : "АКБ";
            _lblBattSub.Text = d.PowerSubtitle;
            if (_lblBattValue != null)
            {
                if (!d.PowerOnline)
                {
                    _lblBattValue.Text = "—";
                    _lblBattValue.Foreground = BrushFromHex(t.FgMuted);
                }
                else
                {
                    _lblBattValue.Text = d.Soc + "%";
                    _lblBattValue.Foreground = BrushFromHex(d.Soc <= 20 ? t.SemRed : (d.Soc <= 45 ? t.SemAmber : t.FgMain));
                }
            }
            _battProgressFill.Background = BrushFromHex(socHex);
            int fillPct = d.PowerOnline ? Math.Max(2, Math.Min(100, d.Soc)) : 0;
            _battFillCol.Width = new GridLength(fillPct, GridUnitType.Star);
            _battEmptyCol.Width = new GridLength(100 - fillPct, GridUnitType.Star);

            string netIconHex;
            string netValHex;
            if (!d.RouterOnline)
            {
                netIconHex = t.FgMuted;
                netValHex = t.FgMuted;
            }
            else if (d.ActiveIspKey == "isp2")
            {
                netIconHex = t.SemAmber;
                netValHex = t.SemAmber;
            }
            else if (d.ActiveIspKey == "lte")
            {
                netIconHex = t.AccentHex;
                netValHex = t.AccentHex;
            }
            else if (d.ActiveIspKey == "offline")
            {
                netIconHex = t.SemRed;
                netValHex = t.SemRed;
            }
            else
            {
                netIconHex = t.AccentHex;
                netValHex = t.FgMain;
            }

            if (_icNetBorder != null && _icNetTxt != null)
            {
                var netCol = (Color)ColorConverter.ConvertFromString(netIconHex);
                _icNetBorder.Background = new SolidColorBrush(Color.FromArgb(t.IsLight ? (byte)28 : (byte)36, netCol.R, netCol.G, netCol.B));
                _icNetTxt.Foreground = new SolidColorBrush(netCol);
            }

            _lblNetTitle.Text = "Интернет";
            if (_lblNetValue != null)
            {
                _lblNetValue.Text = d.RouterOnline ? d.WanName : "—";
                _lblNetValue.Foreground = BrushFromHex(netValHex);
            }

            _lblNetSub.Inlines.Clear();
            if (d.RouterOnline)
            {
                string wanDotCol = d.WanOnline ? (d.ActiveIspKey == "isp2" ? t.SemAmber : t.SemGreen) : t.FgMuted;
                string lteDotCol = d.WwanOnline ? (d.ActiveIspKey == "lte" ? t.AccentHex : t.SemGreen) : t.FgMuted;

                _lblNetSub.Inlines.Add(new System.Windows.Documents.Run(d.WanOnline ? "● " : "○ ") { Foreground = BrushFromHex(wanDotCol) });
                _lblNetSub.Inlines.Add(new System.Windows.Documents.Run("WAN") { Foreground = BrushFromHex(d.WanOnline ? t.FgSecondary : t.FgMuted) });
                _lblNetSub.Inlines.Add(new System.Windows.Documents.Run("   "));
                _lblNetSub.Inlines.Add(new System.Windows.Documents.Run(d.WwanOnline ? "● " : "○ ") { Foreground = BrushFromHex(lteDotCol) });
                _lblNetSub.Inlines.Add(new System.Windows.Documents.Run(string.IsNullOrEmpty(d.LteName) ? "LTE" : d.LteName) { Foreground = BrushFromHex(d.WwanOnline ? t.FgSecondary : t.FgMuted) });
            }
            else
            {
                _lblNetSub.Inlines.Add(new System.Windows.Documents.Run(string.IsNullOrEmpty(d.WanDetail) ? "Нет связи с роутером" : d.WanDetail)
                {
                    Foreground = BrushFromHex(t.FgMuted)
                });
            }

            // 24h Internet chronological timeline (00:00–24:00)
            RenderTimeline24h(
                _netTimelineGrid,
                d.NetSegments,
                stKey =>
                {
                    if (stKey == "isp1") return t.SemGreen;
                    if (stKey == "isp2") return t.SemAmber;
                    if (stKey == "lte") return t.AccentHex;
                    if (stKey == "offline") return t.SemRed;
                    return t.FgMuted;
                },
                stKey => stKey == "isp2" || stKey == "lte" || stKey == "offline"
            );
            if (_netTimelineWrap != null)
            {
                if (d.NetSegments != null && d.NetSegments.Count > 0)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("Интернет сегодня (00:00–24:00):");
                    foreach (var s in d.NetSegments)
                    {
                        string lbl = s.State == "isp1" ? d.Isp1Name : (s.State == "isp2" ? d.Isp2Name : (s.State == "lte" ? d.LteName : "Оффлайн"));
                        sb.AppendFormat("• {0}–{1} · {2} ({3})\n", FormatDayClock(s.FromSec), FormatDayClock(s.ToSec), lbl, FormatCompactDurSec(s.ToSec - s.FromSec));
                    }
                    _netTimelineWrap.ToolTip = sb.ToString().TrimEnd();
                }
                else
                {
                    _netTimelineWrap.ToolTip = "Шкала 00:00–24:00";
                }
            }

            // 24h Grid outage timeline & Today summary card (Option 3)
            if (d.HasTodayStats)
            {
                _lblStatUptime.Text = d.TodayUptimePct.ToString("0.#") + "%";
                string upCol = DashboardWindow.GetGridUptimeColor(d.TodayUptimePct, d.TodayOutages, t.IsLight);
                _lblStatUptime.Foreground = BrushFromHex(upCol);

                if (d.TodayOutages > 0)
                {
                    string offDur = d.TodayGridOffSec > 0 ? (" (" + FormatCompactDurSec(d.TodayGridOffSec) + ")") : "";
                    _lblStatSummary.Text = string.Format("Мин. АКБ {0}%  ·  Откл. {1}{2}", d.TodayMinSoc, d.TodayOutages, offDur);
                }
                else
                {
                    _lblStatSummary.Text = string.Format("Мин. АКБ {0}%  ·  Без отключений", d.TodayMinSoc);
                }

                RenderTimeline24h(
                    _gridTimelineGrid,
                    d.GridSegments,
                    stKey => (stKey == "0") ? t.SemRed : t.SemGreen,
                    stKey => stKey == "0"
                );
                if (_gridTimelineWrap != null)
                {
                    var sb = new StringBuilder();
                    var offs = new List<TimelineSegment>();
                    if (d.GridSegments != null)
                        foreach (var s in d.GridSegments)
                            if (s.State == "0") offs.Add(s);

                    if (offs.Count > 0)
                    {
                        sb.AppendLine("Отключения сегодня (00:00–24:00):");
                        foreach (var o in offs)
                            sb.AppendFormat("• {0}–{1} ({2})\n", FormatDayClock(o.FromSec), FormatDayClock(o.ToSec), FormatCompactDurSec(o.ToSec - o.FromSec));
                    }
                    else
                    {
                        sb.AppendFormat("Сегодня без отключений (00:00–{0})", FormatDayClock(d.DayNowSec));
                    }
                    _gridTimelineWrap.ToolTip = sb.ToString().TrimEnd();
                }
            }
            else
            {
                _lblStatUptime.Text = "—";
                _lblStatUptime.Foreground = BrushFromHex(t.FgMuted);
                _lblStatSummary.Text = "Нет данных за сегодня";
                RenderTimeline24h(_gridTimelineGrid, null, stKey => t.SemGreen, null);
                if (_gridTimelineWrap != null) _gridTimelineWrap.ToolTip = null;
            }

            _eventsPanel.Children.Clear();
            foreach (var ev in d.Events)
            {
                var row = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(0, 0, 0, 2)
                };
                AttachHover(row, "#00FFFFFF", t.FooterHover);
                var rg = new Grid();
                rg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var dot = new Ellipse
                {
                    Width = 7,
                    Height = 7,
                    Fill = BrushFromHex(MapSemanticColor(ev.ColorHex)),
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 5, 9, 0)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = ev.Text, FontSize = 12, Foreground = BrushFromHex(t.FgSecondary), TextWrapping = TextWrapping.Wrap });
                if (!string.IsNullOrEmpty(ev.Time))
                    sp.Children.Add(new TextBlock { Text = ev.Time, FontSize = 11, Foreground = BrushFromHex(t.FgMuted), Margin = new Thickness(0, 1, 0, 0) });

                Grid.SetColumn(dot, 0);
                Grid.SetColumn(sp, 1);
                rg.Children.Add(dot);
                rg.Children.Add(sp);
                row.Child = rg;
                _eventsPanel.Children.Add(row);
            }

            UpdateTrayIcon(d);
        }

        private TrayMenuWindow _activeTrayMenu;

        private static string GetNetNotifyKey(DashboardData d)
        {
            if (d == null) return "";
            if (!d.WanOnline && !d.WwanOnline) return "offline";
            if (!string.IsNullOrEmpty(d.WanName) && d.WanName != "-") return d.WanName.Trim();
            if (!string.IsNullOrEmpty(d.ActiveIspKey)) return d.ActiveIspKey.Trim();
            return "";
        }

        private void ShowWindowsNotification(string title, string message, System.Windows.Forms.ToolTipIcon icon, string clickAction)
        {
            if (_trayIcon == null || !_trayIcon.Visible || _config == null || !_config.NotifyEnabled) return;
            try
            {
                _lastNotifyAction = clickAction ?? "dashboard";
                _trayIcon.BalloonTipTitle = title ?? _config.HomeName;
                _trayIcon.BalloonTipText = message ?? "";
                _trayIcon.BalloonTipIcon = icon;
                _trayIcon.ShowBalloonTip(5000);
            }
            catch { }
        }

        private void ProcessTelemetryNotifications(DashboardData fresh)
        {
            if (fresh == null || fresh.Auth != AuthState.Ok || !fresh.RouterOnline) return;

            string curNetKey = GetNetNotifyKey(fresh);
            if (!_notifyBaselineReady)
            {
                _prevGridOn = fresh.GridOn;
                _prevPowerStuck = fresh.PowerOnline && fresh.PowerStuck;
                _prevNetKey = curNetKey;
                if (fresh.PowerOnline && !fresh.GridOn)
                    _lowBatAlertLevel = (fresh.Soc <= 10) ? 2 : ((fresh.Soc <= 20) ? 1 : 0);
                else
                    _lowBatAlertLevel = 0;
                _notifyBaselineReady = true;
                return;
            }

            DateTime now = DateTime.UtcNow;

            // 1. AC 220V grid outage / recovery
            if (fresh.PowerOnline && fresh.GridOn != _prevGridOn)
            {
                _prevGridOn = fresh.GridOn;
                if (_config != null && _config.NotifyEnabled && _config.NotifyGrid &&
                    (now - _lastGridNotifyUtc).TotalSeconds >= 15)
                {
                    _lastGridNotifyUtc = now;
                    if (!fresh.GridOn)
                    {
                        string sub = string.IsNullOrEmpty(fresh.PowerSubtitle) ? "" : (" (" + fresh.PowerSubtitle + ")");
                        ShowWindowsNotification(
                            fresh.HomeName + " — Нет сети 220В",
                            string.Format("Питание от {0}: {1}%{2}", fresh.StationName, fresh.Soc, sub),
                            System.Windows.Forms.ToolTipIcon.Warning,
                            "dashboard");
                    }
                    else
                    {
                        ShowWindowsNotification(
                            fresh.HomeName + " — Сеть 220В восстановлена",
                            string.Format("Напряжение: {0} В · {1}: {2}%", fresh.GridV, fresh.StationName, fresh.Soc),
                            System.Windows.Forms.ToolTipIcon.Info,
                            "dashboard");
                    }
                }
            }

            // 2. Low battery level thresholds (20% and 10% with hysteresis reset at >= 25%)
            if (fresh.PowerOnline)
            {
                if (fresh.Soc >= 25)
                {
                    _lowBatAlertLevel = 0;
                }
                else if (!fresh.GridOn && !fresh.BatCharging && _config != null && _config.NotifyEnabled && _config.NotifyBattery)
                {
                    if (fresh.Soc <= 10 && _lowBatAlertLevel < 2)
                    {
                        _lowBatAlertLevel = 2;
                        ShowWindowsNotification(
                            string.Format("{0} — Критический заряд {1}%", fresh.StationName, fresh.Soc),
                            string.IsNullOrEmpty(fresh.PowerSubtitle) ? "Заряд станции ниже 10%" : fresh.PowerSubtitle,
                            System.Windows.Forms.ToolTipIcon.Error,
                            "dashboard");
                    }
                    else if (fresh.Soc <= 20 && _lowBatAlertLevel < 1)
                    {
                        _lowBatAlertLevel = 1;
                        ShowWindowsNotification(
                            string.Format("{0} — Низкий заряд {1}%", fresh.StationName, fresh.Soc),
                            string.IsNullOrEmpty(fresh.PowerSubtitle) ? "Заряд станции ниже 20%" : fresh.PowerSubtitle,
                            System.Windows.Forms.ToolTipIcon.Warning,
                            "dashboard");
                    }
                }
            }

            // 3. Station stuck-in-Standby anomaly detection (from router daemon)
            if (fresh.PowerOnline && fresh.PowerStuck != _prevPowerStuck)
            {
                _prevPowerStuck = fresh.PowerStuck;
                if (_config != null && _config.NotifyEnabled && _config.NotifyStationStuck &&
                    (now - _lastStuckNotifyUtc).TotalSeconds >= 15)
                {
                    _lastStuckNotifyUtc = now;
                    if (fresh.PowerStuck)
                    {
                        ShowWindowsNotification(
                            fresh.StationName + " — Зависание в Standby",
                            string.Format("Заряд {0}% · Вход {1} Вт (инв. {2} Вт), заряда нет. Переключите режим в приложении.",
                                fresh.Soc, fresh.GridW, fresh.InvW),
                            System.Windows.Forms.ToolTipIcon.Warning,
                            "dashboard");
                    }
                    else
                    {
                        ShowWindowsNotification(
                            fresh.StationName + " — Выход из зависания",
                            string.Format("Заряд: {0}% · нормальная работа восстановлена", fresh.Soc),
                            System.Windows.Forms.ToolTipIcon.Info,
                            "dashboard");
                    }
                }
            }

            // 4. Internet channel switch / outage
            if (!string.IsNullOrEmpty(curNetKey) && !string.Equals(curNetKey, _prevNetKey, StringComparison.OrdinalIgnoreCase))
            {
                string prevLabel = _prevNetKey;
                _prevNetKey = curNetKey;
                if (_config != null && _config.NotifyEnabled && _config.NotifyInternet &&
                    (now - _lastNetNotifyUtc).TotalSeconds >= 15)
                {
                    _lastNetNotifyUtc = now;
                    if (curNetKey == "offline")
                    {
                        ShowWindowsNotification(
                            fresh.HomeName + " — Нет интернета",
                            "Все каналы интернета недоступны",
                            System.Windows.Forms.ToolTipIcon.Error,
                            "dashboard");
                    }
                    else
                    {
                        string msg = (!string.IsNullOrEmpty(prevLabel) && prevLabel != "offline")
                            ? string.Format("Переключение: {0} → {1}", prevLabel, fresh.WanName)
                            : ("Активный канал: " + fresh.WanName);
                        var ico = (!fresh.WanOnline && fresh.WwanOnline)
                            ? System.Windows.Forms.ToolTipIcon.Warning
                            : System.Windows.Forms.ToolTipIcon.Info;
                        ShowWindowsNotification(
                            fresh.HomeName + " — Интернет: " + fresh.WanName,
                            msg,
                            ico,
                            "dashboard");
                    }
                }
            }
        }

        private void SetupTrayIcon()
        {
            _trayIcon = new System.Windows.Forms.NotifyIcon
            {
                Visible = false,
                Text = _config != null ? _config.HomeName : "Умный дом"
            };

            _trayIcon.BalloonTipClicked += (s, e) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_lastNotifyAction == "settings")
                        OpenSettings();
                    else
                        OpenDashboard();
                }));
            };

            _trayIcon.MouseUp += (s, e) =>
            {
                if (e.Button == System.Windows.Forms.MouseButtons.Left)
                {
                    ToggleStandalone();
                }
                else if (e.Button == System.Windows.Forms.MouseButtons.Right)
                {
                    ShowModernTrayMenu();
                }
            };
        }

        private void ShowModernTrayMenu()
        {
            try { if (_activeTrayMenu != null) _activeTrayMenu.Close(); } catch { }
            var trayTheme = ThemeManager.Resolve(_activeThemeId, true);
            _activeTrayMenu = new TrayMenuWindow(
                trayTheme,
                IsAutostartEnabled(),
                () => ToggleStandalone(),
                () => OpenDashboard(),
                () => TriggerRefresh(true),
                () => OpenSettings(),
                (enable) => SetAutostart(enable),
                () => { CleanupTray(); Application.Current.Shutdown(); }
            );
            _activeTrayMenu.Closed += (s, e) => { _activeTrayMenu = null; };
            _activeTrayMenu.ShowAtCursor();
        }

        private void UpdateTrayIcon(DashboardData d)
        {
            if (_trayIcon == null) return;
            try
            {
                using (var bmp = new System.Drawing.Bitmap(16, 16))
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(System.Drawing.Color.Transparent);

                    bool lightTaskbar = ThemeManager.ReadSystemLightTheme(true);
                    var houseCol = (d.Auth == AuthState.Ok && d.RouterOnline)
                        ? (lightTaskbar ? System.Drawing.Color.FromArgb(245, 28, 28, 32) : System.Drawing.Color.FromArgb(245, 244, 244, 246))
                        : (lightTaskbar ? System.Drawing.Color.FromArgb(165, 90, 90, 98) : System.Drawing.Color.FromArgb(175, 185, 185, 192));

                    string dotHex;
                    if (d.Auth == AuthState.MissingToken) dotHex = "#FBBF24";
                    else if (d.Auth == AuthState.InvalidToken) dotHex = "#F87171";
                    else if (!d.RouterOnline) dotHex = "#9CA3AF";
                    else if (!d.PowerOnline) dotHex = "#FBBF24";
                    else dotHex = !d.GridOn ? "#F87171" : (d.Soc <= 30 ? "#FBBF24" : "#34D399");

                    var accent = System.Drawing.ColorTranslator.FromHtml(dotHex);

                    using (var pen = new System.Drawing.Pen(houseCol, 1.5f))
                    {
                        pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                        pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                        pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                        g.DrawLines(pen, new[] {
                            new System.Drawing.PointF(2f, 7.5f),
                            new System.Drawing.PointF(8f, 2f),
                            new System.Drawing.PointF(14f, 7.5f)
                        });
                        g.DrawLines(pen, new[] {
                            new System.Drawing.PointF(4f, 6.5f),
                            new System.Drawing.PointF(4f, 13.5f),
                            new System.Drawing.PointF(12f, 13.5f),
                            new System.Drawing.PointF(12f, 6.5f)
                        });
                    }
                    using (var br = new System.Drawing.SolidBrush(accent))
                    {
                        g.FillEllipse(br, 6f, 8f, 4.2f, 4.2f);
                    }

                    IntPtr hIcon = bmp.GetHicon();
                    var ico = System.Drawing.Icon.FromHandle(hIcon);
                    _trayIcon.Icon = (System.Drawing.Icon)ico.Clone();
                    _trayIcon.Visible = true;
                    if (_currentIconHandle != IntPtr.Zero) Native.DestroyIcon(_currentIconHandle);
                    _currentIconHandle = hIcon;
                }

                string homeName = !string.IsNullOrEmpty(d.HomeName) ? d.HomeName : (_config != null ? _config.HomeName : "Умный дом");
                string stName = !string.IsNullOrEmpty(d.StationName) ? d.StationName : "АКБ";
                string tip;
                if (d.Auth == AuthState.MissingToken)
                    tip = homeName + ": укажите токен в настройках";
                else if (d.Auth == AuthState.InvalidToken)
                    tip = homeName + ": токен недействителен (401)";
                else if (!d.RouterOnline && !_hasLiveData)
                    tip = homeName + ": нет связи с роутером";
                else if (!d.PowerOnline)
                    tip = string.Format("{0}: {1} оффлайн | {2}", homeName, stName, d.WanName);
                else
                    tip = string.Format("{0} | АКБ {1}% | {2}", d.GridOn ? (d.GridV + "В") : "НЕТ 220В", d.Soc, d.WanName);

                if (d.Auth == AuthState.Ok && !d.RouterOnline && _hasLiveData)
                    tip = "[Нет связи] " + tip;

                _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            }
            catch (Exception ex) { EntryPoint.Trace("TrayIcon EX: " + ex); }
        }

        private void CleanupTray()
        {
            RestoreStartMenuShift();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            if (_currentIconHandle != IntPtr.Zero)
            {
                Native.DestroyIcon(_currentIconHandle);
                _currentIconHandle = IntPtr.Zero;
            }
        }

        private bool IsAutostartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegPath, false))
                    return key != null && key.GetValue(RunRegName) != null;
            }
            catch { return false; }
        }

        private void SetAutostart(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegPath, true))
                {
                    if (key == null) return;
                    if (enable) key.SetValue(RunRegName, "\"" + Process.GetCurrentProcess().MainModule.FileName + "\"");
                    else key.DeleteValue(RunRegName, false);
                }
            }
            catch { }
        }

        private void ToggleStandalone()
        {
            if (_isPinnedStandalone && IsVisible)
            {
                _isPinnedStandalone = false;
                HidePanel();
                return;
            }

            _isPinnedStandalone = true;
            _isAttachedToStart = false;

            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            var pri = System.Windows.Forms.Screen.PrimaryScreen;
            double bottomDip = pri.Bounds.Bottom / sy;
            double rightDip = pri.Bounds.Right / sx;

            // Keep cleanly above taskbar even if taskbar is auto-hide or 48px high
            IntPtr trayHwnd = Native.FindWindow("Shell_TrayWnd", null);
            if (trayHwnd != IntPtr.Zero)
            {
                Native.RECT tr;
                if (Native.GetWindowRect(trayHwnd, out tr) && tr.Top > pri.Bounds.Top + 200 && tr.Top < pri.Bounds.Bottom)
                    bottomDip = tr.Top / sy;
                else
                    bottomDip -= 48;
            }
            else
            {
                bottomDip -= 48;
            }

            double h = Math.Min(740, bottomDip - 24);
            Height = h;
            Width = PanelWidthDip;
            Left = rightDip - Width - 12;
            Top = bottomDip - Height - 12;
            ShowPanelSmooth();
        }

        private Native.IAppVisibility _appVis;
        private bool _appVisInitDone = false;

        private bool IsLauncherVisibleSafe()
        {
            try
            {
                if (!_appVisInitDone)
                {
                    _appVisInitDone = true;
                    _appVis = (Native.IAppVisibility)new Native.AppVisibility();
                }
                if (_appVis != null)
                {
                    bool vis;
                    if (_appVis.IsLauncherVisible(out vis) == 0)
                        return vis;
                }
            }
            catch (Exception ex)
            {
                EntryPoint.Trace("AppVisibility EX: " + ex.Message);
                _appVis = null;
            }
            return false;
        }

        private void LoadSavedLayout()
        {
            try
            {
                string p = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "layout.txt");
                if (!File.Exists(p)) return;
                var parts = File.ReadAllText(p).Trim().Split(',');
                if (parts.Length == 4)
                {
                    int l, t, r, b;
                    if (int.TryParse(parts[0], out l) && int.TryParse(parts[1], out t) &&
                        int.TryParse(parts[2], out r) && int.TryParse(parts[3], out b) &&
                        (r - l) >= 400 && (b - t) >= 400)
                    {
                        var loadedRect = new Native.RECT { Left = l, Top = t, Right = r, Bottom = b };
                        _settledRectByMonitor[GetMonitorKeyForPoint(l + 20, t + 20)] = loadedRect;
                    }
                }
            }
            catch { }
        }

        private void SaveLayout(Native.RECT r)
        {
            try
            {
                string p = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "layout.txt");
                File.WriteAllText(p, string.Format("{0},{1},{2},{3}", r.Left, r.Top, r.Right, r.Bottom));
            }
            catch { }
        }

        private Dictionary<string, Native.RECT> _settledRectByMonitor = new Dictionary<string, Native.RECT>();
        private DateTime _startOpenedUtc = DateTime.MinValue;
        private bool _postAnimRefined = false;
        private int _refinePassCount = 0;

        private static IntPtr GetStartCoreHwnd()
        {
            IntPtr h = Native.FindWindow("Windows.UI.Core.CoreWindow", "Пуск");
            if (h == IntPtr.Zero) h = Native.FindWindow("Windows.UI.Core.CoreWindow", "Start");
            return h;
        }

        private static string GetMonitorKeyForPoint(int x, int y)
        {
            try
            {
                var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(x, y));
                var b = scr.Bounds;
                return string.Format("{0}_{1}_{2}_{3}", b.Left, b.Top, b.Width, b.Height);
            }
            catch
            {
                var b = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                return string.Format("{0}_{1}_{2}_{3}", b.Left, b.Top, b.Width, b.Height);
            }
        }

        private static int GetScreenBaseLeft(Native.RECT wr)
        {
            try
            {
                var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(wr.Left + 240, wr.Top + 200));
                return scr.Bounds.Left;
            }
            catch
            {
                return System.Windows.Forms.Screen.PrimaryScreen.Bounds.Left;
            }
        }

        private static Native.RECT OffsetRectX(Native.RECT r, int dx)
        {
            return new Native.RECT { Left = r.Left + dx, Top = r.Top, Right = r.Right + dx, Bottom = r.Bottom };
        }

        private void GetTargetDpiScale(int pxX, int pxY, out double sx, out double sy)
        {
            if (Native.TryGetDpiScaleForPoint(pxX, pxY, out sx, out sy)) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        }

        private int ComputeDesiredStartShiftPx(Native.RECT wr)
        {
            if (_config == null || !_config.CenterStart) return 0;
            double sx, sy;
            GetTargetDpiScale(wr.Left + 240, wr.Top + 200, out sx, out sy);
            return (int)Math.Round((PanelWidthDip + GapPx) * sx * 0.5);
        }

        private int EnsureStartMenuShift()
        {
            try
            {
                IntPtr startHwnd = GetStartCoreHwnd();
                if (startHwnd == IntPtr.Zero) return 0;

                Native.RECT wr;
                if (!Native.GetWindowRect(startHwnd, out wr)) return 0;
                if ((wr.Right - wr.Left) < 600) return 0;

                int baseLeft = GetScreenBaseLeft(wr);
                int desired = ComputeDesiredStartShiftPx(wr);
                int targetLeft = baseLeft + desired;

                if (Math.Abs(wr.Left - targetLeft) > 1)
                {
                    Native.SetWindowPos(startHwnd, IntPtr.Zero, targetLeft, wr.Top, 0, 0,
                        Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
                    Native.GetWindowRect(startHwnd, out wr);
                }

                int actual = wr.Left - baseLeft;
                return (Math.Abs(actual) <= 600) ? actual : 0;
            }
            catch { return 0; }
        }

        private void RestoreStartMenuShift()
        {
            try
            {
                IntPtr startHwnd = GetStartCoreHwnd();
                if (startHwnd == IntPtr.Zero) return;

                Native.RECT wr;
                if (!Native.GetWindowRect(startHwnd, out wr)) return;
                int baseLeft = GetScreenBaseLeft(wr);
                int diff = wr.Left - baseLeft;
                if (Math.Abs(diff) > 1 && Math.Abs(diff) <= 600)
                {
                    Native.SetWindowPos(startHwnd, IntPtr.Zero, baseLeft, wr.Top, 0, 0,
                        Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
                }
            }
            catch { }
        }

        private void PollTick(object sender, EventArgs e)
        {
            bool launcherVis = IsLauncherVisibleSafe();
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero && !launcherVis) return;

            IntPtr myHwnd = new WindowInteropHelper(this).Handle;
            if (myHwnd != IntPtr.Zero && fg == myHwnd) return;

            if (fg != IntPtr.Zero)
            {
                uint pid;
                Native.GetWindowThreadProcessId(fg, out pid);
                if (pid != _cachedPid)
                {
                    _cachedPid = pid;
                    _cachedProcName = Native.GetProcessNameSafe(pid);
                }
            }

            bool isStart = launcherVis ||
                string.Equals(_cachedProcName, "StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase);

            if (isStart)
            {
                int appliedShift = EnsureStartMenuShift();

                if (!_isAttachedToStart)
                {
                    if (_startOpenedUtc == DateTime.MinValue)
                        _startOpenedUtc = DateTime.UtcNow;

                    string curMonKey = null;
                    IntPtr sh = GetStartCoreHwnd();
                    if (sh != IntPtr.Zero)
                    {
                        Native.RECT swr;
                        if (Native.GetWindowRect(sh, out swr) && (swr.Right - swr.Left) > 100)
                            curMonKey = GetMonitorKeyForPoint(swr.Left + 240, swr.Top + 200);
                    }

                    Native.RECT cachedBaseRect = new Native.RECT();
                    bool hasMonCache = !string.IsNullOrEmpty(curMonKey) &&
                        _settledRectByMonitor.TryGetValue(curMonKey, out cachedBaseRect);

                    if (hasMonCache)
                    {
                        // Instant VSync slide-up synced with Start menu from millisecond 0!
                        _isPinnedStandalone = false;
                        var effectiveRect = OffsetRectX(cachedBaseRect, appliedShift);
                        _cachedStartRect = effectiveRect;
                        _postAnimRefined = false;
                        _refinePassCount = 0;
                        PositionLeftOfStart(effectiveRect, false);
                        ShowPanelSmooth(true);
                        _isAttachedToStart = true;
                    }
                    else
                    {
                        Native.RECT startRect;
                        bool isSettled;
                        bool got = TryGetStartCardRect(fg, out startRect, out isSettled);
                        double elapsedOpen = (DateTime.UtcNow - _startOpenedUtc).TotalMilliseconds;
                        if ((got && isSettled) || (elapsedOpen >= 260 && got))
                        {
                            _isPinnedStandalone = false;
                            // Do NOT lock or cache until Win11 slide-up animation finishes (>= 320ms)
                            _cachedStartRect = startRect;
                            _postAnimRefined = false;
                            _refinePassCount = 0;
                            PositionLeftOfStart(startRect, false);
                            ShowPanelSmooth(true);
                            _isAttachedToStart = true;
                        }
                    }
                }
                else if (!_postAnimRefined)
                {
                    double elapsedMs = (DateTime.UtcNow - _startOpenedUtc).TotalMilliseconds;
                    double targetDelay = (_refinePassCount == 0) ? 320.0 : 540.0;
                    if (elapsedMs >= targetDelay)
                    {
                        Native.RECT refinedRect;
                        bool isSettled;
                        if (TryGetStartCardRect(fg, out refinedRect, out isSettled) && isSettled)
                        {
                            bool moved =
                                Math.Abs(refinedRect.Left - _cachedStartRect.Left) > 2 ||
                                Math.Abs(refinedRect.Top - _cachedStartRect.Top) > 2 ||
                                Math.Abs(refinedRect.Bottom - _cachedStartRect.Bottom) > 2;

                            if (moved)
                            {
                                _cachedStartRect = refinedRect;
                                PositionLeftOfStart(refinedRect, true);
                            }

                            if (moved && _refinePassCount == 0)
                            {
                                // Start menu was still settling at 320ms; confirm once more at 540ms before caching
                                _refinePassCount = 1;
                            }
                            else
                            {
                                var baseRect = OffsetRectX(refinedRect, -appliedShift);
                                string monKey = GetMonitorKeyForPoint(baseRect.Left + 20, baseRect.Top + 20);
                                _settledRectByMonitor[monKey] = baseRect;
                                _postAnimRefined = true;
                                SaveLayout(baseRect);
                            }
                        }
                        else if (elapsedMs >= 700.0)
                        {
                            _postAnimRefined = true;
                        }
                    }
                }
                return;
            }

            // Start closed
            _startOpenedUtc = DateTime.MinValue;
            _postAnimRefined = false;
            _refinePassCount = 0;
            if (_isAttachedToStart)
            {
                _isAttachedToStart = false;
                HidePanel(true);
            }
            else if (_isPinnedStandalone && IsVisible)
            {
                if (DateTime.UtcNow > _standaloneShowUntil && !IsMouseOver)
                {
                    if (fg != _standalonePrevFg)
                    {
                        _isPinnedStandalone = false;
                        HidePanel(true);
                    }
                }
            }
        }

        private DateTime _standaloneShowUntil = DateTime.MinValue;
        private IntPtr _standalonePrevFg = IntPtr.Zero;

        private bool TryGetStartCardRect(IntPtr fg, out Native.RECT result, out bool isSettled)
        {
            isSettled = false;

            IntPtr startHwnd = Native.FindWindow("Windows.UI.Core.CoreWindow", "Пуск");
            if (startHwnd == IntPtr.Zero) startHwnd = Native.FindWindow("Windows.UI.Core.CoreWindow", "Start");
            IntPtr target = (startHwnd != IntPtr.Zero) ? startHwnd : fg;

            Native.RECT winRect = new Native.RECT(), extRect = new Native.RECT();
            if (target != IntPtr.Zero)
            {
                Native.GetWindowRect(target, out winRect);
                Native.DwmGetWindowAttribute(target, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out extRect, Marshal.SizeOf(typeof(Native.RECT)));
            }

            result = (extRect.Right > extRect.Left && extRect.Bottom > extRect.Top) ? extRect : winRect;

            bool gotExactUia = false;
            try
            {
                var root = (target != IntPtr.Zero) ? AutomationElement.FromHandle(target) : null;
                if (root != null)
                {
                    var walker = TreeWalker.RawViewWalker;
                    var child = walker.GetFirstChild(root);
                    int idx = 0;

                    Rect topLevelRect = Rect.Empty;
                    Rect headerCtrlRect = Rect.Empty;
                    Rect footerCtrlRect = Rect.Empty;

                    while (child != null && idx < 20)
                    {
                        idx++;
                        try
                        {
                            var br = child.Current.BoundingRectangle;
                            string aid = child.Current.AutomationId ?? "";
                            if (!br.IsEmpty && !double.IsInfinity(br.Left) && br.Width > 0 && br.Height > 0)
                            {
                                double midY = (!topLevelRect.IsEmpty && topLevelRect.Height > 200)
                                    ? (topLevelRect.Top + topLevelRect.Height * 0.55)
                                    : (winRect.Top + Math.Max(200.0, (winRect.Bottom - winRect.Top) * 0.5));
                                if (aid == "TopLevelRoot") topLevelRect = br;
                                else if (aid == "ShowHideCompanion") headerCtrlRect = br;
                                else if (aid == "UserControl" && br.Top > midY) footerCtrlRect = br;
                            }
                        }
                        catch { }
                        child = walker.GetNextSibling(child);
                    }

                    if (!topLevelRect.IsEmpty && topLevelRect.Height >= 500 && !headerCtrlRect.IsEmpty && !footerCtrlRect.IsEmpty)
                    {
                        result = new Native.RECT
                        {
                            Left = (int)Math.Round(topLevelRect.Left) - 1,
                            Top = (int)Math.Round(headerCtrlRect.Top) - 17,
                            Right = (int)Math.Round(topLevelRect.Right),
                            Bottom = (int)Math.Round(footerCtrlRect.Bottom) + 13
                        };
                        gotExactUia = true;
                        isSettled = true;
                    }
                }
            }
            catch { }

            if (!gotExactUia)
            {
                int rw = result.Right - result.Left;
                int rh = result.Bottom - result.Top;
                if (rw >= 800 && rw <= 920 && rh >= 800 && rh <= 960)
                {
                    result = new Native.RECT
                    {
                        Left = result.Left - 129,
                        Top = result.Top + 12,
                        Right = result.Left - 129 + 833,
                        Bottom = result.Bottom - 12
                    };
                }
                else
                {
                    var pri = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                    int startW = 833;
                    int startH = Math.Min(866, pri.Height - 100);
                    int bottom = pri.Bottom - 60;
                    int left = pri.Left + (pri.Width - startW) / 2 - 142;
                    result = new Native.RECT { Left = left, Top = bottom - startH, Right = left + startW, Bottom = bottom };
                }
            }

            return true;
        }

        private double _targetLeftDip;
        private double _targetTopDip;
        private double _targetWidthDip = PanelWidthDip;
        private double _targetHeightDip = 866;
        private double _targetScaleX = 1.0;
        private double _targetScaleY = 1.0;

        private void PositionLeftOfStart(Native.RECT startPx, bool applyNow)
        {
            double sx, sy;
            GetTargetDpiScale(startPx.Left + 20, startPx.Top + 20, out sx, out sy);
            _targetScaleX = sx;
            _targetScaleY = sy;

            double startLeft = startPx.Left / sx;
            double startTop = startPx.Top / sy;
            double startHeight = (startPx.Bottom - startPx.Top) / sy;

            double targetHeight = Math.Max(520, Math.Min(startHeight, 1000));
            double targetLeft = startLeft - PanelWidthDip - GapPx;
            double targetTop = startTop + (startHeight - targetHeight);

            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(startPx.Left + 20, startPx.Top + 20));
            double monLeft = screen.Bounds.Left / sx;
            if (targetLeft < monLeft + 8)
                targetLeft = monLeft + 8;

            _targetWidthDip = PanelWidthDip;
            _targetHeightDip = targetHeight;
            _targetLeftDip = targetLeft;
            _targetTopDip = targetTop;

            if (_animActive && !_animHiding)
                _animToY = _targetTopDip;

            Width = _targetWidthDip;
            Height = _targetHeightDip;
            Left = _targetLeftDip;
            Top = _targetTopDip;

            if (applyNow && IsVisible)
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    Native.SetWindowPos(hwnd, Native.HWND_TOPMOST,
                        (int)Math.Round(_targetLeftDip * sx), (int)Math.Round(_targetTopDip * sy),
                        (int)Math.Round(_targetWidthDip * sx), (int)Math.Round(_targetHeightDip * sy),
                        Native.SWP_NOACTIVATE);
                }
            }
        }

        // === VSync 60/120/144Hz Fluent slide-up / slide-down animation ===
        private bool _animActive = false;
        private bool _animHiding = false;
        private long _animStartTicks = 0;
        private double _animDurationMs = 210.0;
        private double _animFromY = 0;
        private double _animToY = 0;
        private double _animFromOp = 0;
        private double _animToOp = 1;

        private void StopSlideAnim()
        {
            if (_animActive)
            {
                CompositionTarget.Rendering -= OnAnimFrame;
                _animActive = false;
            }
        }

        private void OnAnimFrame(object sender, EventArgs e)
        {
            if (!_animHiding && _isAttachedToStart && _config != null && _config.CenterStart)
                EnsureStartMenuShift();

            double elapsedMs = (Stopwatch.GetTimestamp() - _animStartTicks) * 1000.0 / Stopwatch.Frequency;
            double t = Math.Max(0.0, Math.Min(1.0, elapsedMs / _animDurationMs));

            // Win11 Fluent Expo/Quartic Ease-Out on open, smooth Ease-In on close
            double easePos = _animHiding ? (t * t) : (1.0 - Math.Pow(1.0 - t, 4.0));
            double easeOp = _animHiding ? t : Math.Min(1.0, t * 1.45);

            double curY = _animFromY + (_animToY - _animFromY) * easePos;
            double curOp = _animFromOp + (_animToOp - _animFromOp) * easeOp;

            Opacity = curOp;

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                double sx = _targetScaleX > 0 ? _targetScaleX : 1.0;
                double sy = _targetScaleY > 0 ? _targetScaleY : 1.0;
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST,
                    (int)Math.Round(_targetLeftDip * sx), (int)Math.Round(curY * sy),
                    (int)Math.Round(_targetWidthDip * sx), (int)Math.Round(_targetHeightDip * sy),
                    Native.SWP_NOACTIVATE);
            }

            if (t >= 1.0)
            {
                StopSlideAnim();
                Top = _animToY;
                Opacity = _animToOp;
                if (_animHiding)
                {
                    Hide();
                }
            }
        }

        private void ShowPanelSmooth(bool slideUp = true)
        {
            StopSlideAnim();

            if ((DateTime.UtcNow - _lastSuccessUtc).TotalSeconds >= 5.0)
                TriggerRefresh(false);

            if (_isPinnedStandalone)
            {
                _standalonePrevFg = Native.GetForegroundWindow();
                _standaloneShowUntil = DateTime.UtcNow.AddMilliseconds(400);
                _targetLeftDip = Left;
                _targetTopDip = Top;
                _targetWidthDip = Width;
                _targetHeightDip = Height;
                var dpiNow = VisualTreeHelper.GetDpi(this);
                _targetScaleX = dpiNow.DpiScaleX > 0 ? dpiNow.DpiScaleX : 1.0;
                _targetScaleY = dpiNow.DpiScaleY > 0 ? dpiNow.DpiScaleY : 1.0;
            }

            double offset = slideUp ? 64.0 : 0.0;
            _animHiding = false;
            _animFromY = _targetTopDip + offset;
            _animToY = _targetTopDip;
            _animFromOp = 0.0;
            _animToOp = 1.0;
            _animDurationMs = 220.0;

            Top = _animFromY;
            Opacity = 0.0;

            if (!IsVisible)
            {
                Show();
            }

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                double sx = _targetScaleX > 0 ? _targetScaleX : 1.0;
                double sy = _targetScaleY > 0 ? _targetScaleY : 1.0;
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST,
                    (int)Math.Round(_targetLeftDip * sx), (int)Math.Round(_animFromY * sy),
                    (int)Math.Round(_targetWidthDip * sx), (int)Math.Round(_targetHeightDip * sy),
                    Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                Native.SendMessage(hwnd, Native.WM_NCACTIVATE, new IntPtr(1), IntPtr.Zero);
            }

            _animStartTicks = Stopwatch.GetTimestamp();
            _animActive = true;
            CompositionTarget.Rendering += OnAnimFrame;
        }

        private void HidePanel(bool slideDown = true)
        {
            if (!IsVisible) return;
            StopSlideAnim();

            if (!slideDown)
            {
                Opacity = 0;
                Hide();
                return;
            }

            _animHiding = true;
            _animFromY = _targetTopDip;
            _animToY = _targetTopDip + 32.0;
            _animFromOp = Opacity;
            _animToOp = 0.0;
            _animDurationMs = 110.0;
            _animStartTicks = Stopwatch.GetTimestamp();
            _animActive = true;
            CompositionTarget.Rendering += OnAnimFrame;
        }

        private void OpenDashboard(string customBaseUrl = null, bool includeToken = true)
        {
            if (!includeToken)
            {
                try
                {
                    PanelConfig targetCfg = !string.IsNullOrEmpty(customBaseUrl)
                        ? new PanelConfig { RouterUrl = customBaseUrl }
                        : (_config ?? new PanelConfig());
                    Process.Start(new ProcessStartInfo(targetCfg.GetAdminDashboardUrl()) { UseShellExecute = true });
                }
                catch { }
                return;
            }

            if (_config == null || string.IsNullOrWhiteSpace(_config.Token))
            {
                OpenSettings();
                return;
            }

            bool dismissedStart = Native.DismissStartMenuIfOpen();
            _isPinnedStandalone = false;
            HidePanel(true);

            Action showAndFocus = () =>
            {
                try
                {
                    if (_dashboardWin != null)
                    {
                        _dashboardWin.UpdateConfigAndTheme(_config, _activeThemeId);
                        EnsureWindowForeground(_dashboardWin);
                        return;
                    }
                }
                catch { _dashboardWin = null; }

                _dashboardWin = new DashboardWindow(_config, _activeThemeId, () => OpenSettings());
                _dashboardWin.Closed += (s, e) => { _dashboardWin = null; };
                EnsureWindowForeground(_dashboardWin);
            };

            RunAfterStartDismissed(dismissedStart, showAndFocus);
        }
    }

    public static class EntryPoint
    {
        public static void Trace(string msg)
        {
            try { File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "error.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg + "\r\n"); } catch { }
        }

        [STAThread]
        public static void Main()
        {
            bool createdNew;
            using (var mutex = new System.Threading.Mutex(true, "HomeDashboardPanel_SingleInstance", out createdNew))
            {
                if (!createdNew) return;
                Native.SetProcessDPIAware();
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s, ex) =>
                {
                    Trace("DISPATCHER EX: " + ex.Exception);
                    ex.Handled = true;
                };
                try
                {
                    var win = new PanelWindow();
                    app.Run();
                }
                catch (Exception ex)
                {
                    Trace("STARTUP EX: " + ex);
                }
            }
        }
    }
}
