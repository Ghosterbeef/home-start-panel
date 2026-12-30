using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;

namespace HomeStartPanelWidget
{
    internal sealed class TrackedWidget
    {
        public string Id;
        public WidgetSize Size;
        public bool IsActive;
        public string SentTemplateKey = "";
        public string LastDataJson = "";
    }

    internal sealed class WidgetTelemetry
    {
        public bool Ok;
        public string Error = "";
        public string HomeName = "Умный дом";
        public string StationName = "АКБ";
        public bool GridOn = true;
        public int GridV = 0;
        public bool PowerOnline = false;
        public int Soc = 0;
        public int BatStatus = 0; // 0=idle, 1=charging, 2=discharging
        public int PowerWatts = 0;
        public string EstTime = "";
        public string NetName = "—";
        public bool NetOnline = false;
        public bool NetBackup = false;
        public string UpdatedAt = "";
    }

    [ComVisible(true)]
    [Guid("6F8A4D2E-9C1B-4E7A-8B3D-5A2F1C9E4B70")]
    public sealed class HomeWidgetProvider : IWidgetProvider
    {
        private const string TemplateVersion = "v3";
        private static readonly ConcurrentDictionary<string, TrackedWidget> _widgets = new ConcurrentDictionary<string, TrackedWidget>();
        private static readonly HttpClient _http = CreateHttpClient();
        private static Timer _refreshTimer;
        private static int _refreshInFlight = 0;

        public static readonly ManualResetEvent EmptyWidgetListEvent = new ManualResetEvent(false);

        private static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler { UseProxy = false, UseCookies = false };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        }

        public static void RecoverExistingWidgets()
        {
            try
            {
                var infos = WidgetManager.GetDefault().GetWidgetInfos();
                if (infos != null)
                {
                    foreach (var info in infos)
                    {
                        var ctx = info.WidgetContext;
                        if (ctx == null || string.IsNullOrEmpty(ctx.Id)) continue;
                        _widgets[ctx.Id] = new TrackedWidget
                        {
                            Id = ctx.Id,
                            Size = ctx.Size,
                            IsActive = ctx.IsActive,
                            SentTemplateKey = info.CustomState ?? ""
                        };
                    }
                    Program.Log("Recovered widgets: " + _widgets.Count);
                    if (_widgets.Count > 0)
                    {
                        EnsureTimer();
                        TriggerRefreshAll();
                    }
                }
            }
            catch (Exception ex)
            {
                Program.Log("RecoverExistingWidgets EX: " + ex.Message);
            }
        }

        public static void Shutdown()
        {
            try
            {
                if (_refreshTimer != null)
                {
                    _refreshTimer.Dispose();
                    _refreshTimer = null;
                }
            }
            catch { }
        }

        private static void EnsureTimer()
        {
            if (_refreshTimer == null)
            {
                _refreshTimer = new Timer(_ =>
                {
                    if (_widgets.Count > 0)
                        TriggerRefreshAll();
                }, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
            }
        }

        public void CreateWidget(WidgetContext widgetContext)
        {
            string id = widgetContext.Id;
            Program.Log("CreateWidget id=" + id + " size=" + widgetContext.Size);
            _widgets[id] = new TrackedWidget
            {
                Id = id,
                Size = widgetContext.Size,
                IsActive = widgetContext.IsActive
            };
            EmptyWidgetListEvent.Reset();
            EnsureTimer();
            TriggerRefreshAll();
        }

        public void DeleteWidget(string widgetId, string customState)
        {
            Program.Log("DeleteWidget id=" + widgetId);
            TrackedWidget removed;
            _widgets.TryRemove(widgetId, out removed);
            if (_widgets.IsEmpty)
            {
                EmptyWidgetListEvent.Set();
            }
        }

        public void OnActionInvoked(WidgetActionInvokedArgs actionInvokedArgs)
        {
            Program.Log("OnActionInvoked verb=" + actionInvokedArgs.Verb);
            if (actionInvokedArgs.Verb == "refresh")
            {
                TriggerRefreshAll();
            }
        }

        public void OnWidgetContextChanged(WidgetContextChangedArgs contextChangedArgs)
        {
            var ctx = contextChangedArgs.WidgetContext;
            if (ctx != null && _widgets.TryGetValue(ctx.Id, out var w))
            {
                w.Size = ctx.Size;
                w.IsActive = ctx.IsActive;
                Program.Log("OnWidgetContextChanged id=" + ctx.Id + " size=" + ctx.Size + " active=" + ctx.IsActive);
                TriggerRefreshAll();
            }
        }

        public void Activate(WidgetContext widgetContext)
        {
            Program.Log("Activate id=" + widgetContext.Id + " size=" + widgetContext.Size);
            _widgets.AddOrUpdate(
                widgetContext.Id,
                id => new TrackedWidget { Id = id, Size = widgetContext.Size, IsActive = true },
                (id, existing) =>
                {
                    existing.Size = widgetContext.Size;
                    existing.IsActive = true;
                    return existing;
                });
            EnsureTimer();
            TriggerRefreshAll();
        }

        public void Deactivate(string widgetId)
        {
            Program.Log("Deactivate id=" + widgetId);
            if (_widgets.TryGetValue(widgetId, out var w))
                w.IsActive = false;
        }

        private static void TriggerRefreshAll()
        {
            if (Interlocked.CompareExchange(ref _refreshInFlight, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var data = FetchTelemetry();
                    foreach (var kv in _widgets)
                    {
                        PushUpdate(kv.Value, data);
                    }
                }
                catch (Exception ex)
                {
                    Program.Log("TriggerRefreshAll EX: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _refreshInFlight, 0);
                }
            });
        }

        private static (string RouterUrl, string Token, string HomeName, string StationName, string Isp1, string Isp2, string Lte) LoadPanelConfig()
        {
            string routerUrl = "http://192.168.1.1";
            string token = "";
            string homeName = "Умный дом";
            string stationName = "АКБ";
            string isp1 = "WAN 1";
            string isp2 = "WAN 2";
            string lte = "LTE";

            try
            {
                string[] candidates = new[]
                {
                    Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "config.json")),
                    Path.Combine(AppContext.BaseDirectory, "config.json"),
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "AppData", "Local", "Programs", "HomeDashboardPanel", "config.json"),
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Programs", "HomeDashboardPanel", "config.json")
                };
                string path = null;
                foreach (string c in candidates)
                {
                    if (!string.IsNullOrEmpty(c) && File.Exists(c))
                    {
                        path = c;
                        break;
                    }
                }
                if (path != null)
                {
                    using (var doc = JsonDocument.Parse(File.ReadAllText(path)))
                    {
                        var root = doc.RootElement;
                        routerUrl = GetStr(root, "router_url", routerUrl);
                        token = GetStr(root, "token", "").Trim();
                        homeName = GetStr(root, "home_name", homeName);
                        stationName = GetStr(root, "station_name", stationName);
                        isp1 = GetStr(root, "isp1_name", isp1);
                        isp2 = GetStr(root, "isp2_name", isp2);
                        lte = GetStr(root, "lte_name", lte);
                    }
                }
            }
            catch (Exception ex)
            {
                Program.Log("LoadPanelConfig EX: " + ex.Message);
            }

            routerUrl = (routerUrl ?? "").Trim().TrimEnd('/');
            if (!routerUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !routerUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                routerUrl = "http://" + routerUrl;

            return (routerUrl, token, homeName, stationName, isp1, isp2, lte);
        }

        private static WidgetTelemetry FetchTelemetry()
        {
            var cfg = LoadPanelConfig();
            var t = new WidgetTelemetry
            {
                HomeName = cfg.HomeName,
                StationName = cfg.StationName,
                UpdatedAt = DateTime.Now.ToString("HH:mm")
            };

            if (string.IsNullOrEmpty(cfg.Token))
            {
                t.Ok = false;
                t.Error = "Укажите токен в Home Start Panel";
                return t;
            }

            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, cfg.RouterUrl + "/cgi-bin/api?action=panel_summary");
                req.Headers.TryAddWithoutValidation("Cookie", "panel_token=" + cfg.Token);
                using (var resp = _http.Send(req))
                {
                    if ((int)resp.StatusCode == 401)
                    {
                        t.Ok = false;
                        t.Error = "Токен недействителен";
                        return t;
                    }
                    resp.EnsureSuccessStatusCode();
                    string json = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                    using (var doc = JsonDocument.Parse(json))
                    {
                        var root = doc.RootElement;
                        string isp1 = cfg.Isp1;
                        string isp2 = cfg.Isp2;
                        string lte = cfg.Lte;
                        if (root.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
                        {
                            t.HomeName = GetStr(meta, "home_name", t.HomeName);
                            t.StationName = GetStr(meta, "station_name", t.StationName);
                            isp1 = GetStr(meta, "isp1_name", isp1);
                            isp2 = GetStr(meta, "isp2_name", isp2);
                            lte = GetStr(meta, "lte_name", lte);
                        }

                        string scenario = GetStr(root, "scenario", "0");
                        string activeIsp = GetStr(root, "active_isp", "");
                        string wan = GetStr(root, "wan", "offline");
                        string wwan = GetStr(root, "wwan", "offline");

                        if (scenario == "1" && wan == "online")
                        {
                            t.NetOnline = true;
                            if (activeIsp == "isp2") { t.NetName = isp2; t.NetBackup = true; }
                            else { t.NetName = isp1; t.NetBackup = false; }
                        }
                        else if (scenario == "2" || wwan == "online")
                        {
                            t.NetOnline = true;
                            t.NetBackup = true;
                            t.NetName = lte;
                        }
                        else
                        {
                            t.NetOnline = false;
                            t.NetName = "Офлайн";
                        }

                        if (root.TryGetProperty("power", out var pwr) && pwr.ValueKind == JsonValueKind.Object)
                        {
                            t.PowerOnline = GetBool(pwr, "online", false);
                            t.GridOn = GetBool(pwr, "grid_present", true);
                            t.GridV = (int)Math.Round(GetDbl(pwr, "grid_v", 0));
                            t.Soc = Math.Max(0, Math.Min(100, GetInt(pwr, "soc", 0)));
                            t.BatStatus = GetInt(pwr, "bat_status", 0);
                            int acOutW = GetInt(pwr, "ac_out_w", 0);
                            int batW = GetInt(pwr, "bat_w", 0);
                            t.PowerWatts = (t.BatStatus == 2 && acOutW > 0) ? acOutW : batW;
                            int estMin = GetInt(pwr, "est_min", 0);
                            if (estMin > 0)
                            {
                                int h = estMin / 60;
                                int m = estMin % 60;
                                t.EstTime = h > 0 ? string.Format("~{0}ч {1:00}м", h, m) : string.Format("~{0}м", m);
                            }
                        }
                        t.Ok = true;
                    }
                }
            }
            catch (Exception ex)
            {
                t.Ok = false;
                t.Error = "Нет связи с роутером";
                Program.Log("FetchTelemetry EX: " + ex.Message);
            }
            return t;
        }

        private static void PushUpdate(TrackedWidget w, WidgetTelemetry d)
        {
            try
            {
                string gridVal = d.Ok ? (d.GridOn ? (d.GridV + " В") : "Нет 220В") : "—";
                string gridLbl = d.Ok ? (d.GridOn ? "Сеть 220В" : "От АКБ") : "Нет связи";
                string gridCol = d.Ok ? (d.GridOn ? "Default" : "Attention") : "Warning";

                string batVal = d.Ok && d.PowerOnline ? (d.Soc + "%") : "—";
                string batCol = (!d.Ok || !d.PowerOnline) ? "Default" : (d.Soc <= 20 ? "Attention" : (d.Soc <= 45 ? "Warning" : "Default"));
                string batLbl = d.StationName;
                string batSub = "";
                if (d.Ok && d.PowerOnline)
                {
                    string arrow = d.BatStatus == 1 ? "↑ " : (d.BatStatus == 2 ? "↓ " : "");
                    if (d.PowerWatts > 0)
                        batSub = arrow + d.PowerWatts + " Вт" + (string.IsNullOrEmpty(d.EstTime) ? "" : (" · " + d.EstTime));
                    else
                        batSub = d.BatStatus == 1 ? "Зарядка" : "Ожидание";

                    if (!d.GridOn && d.PowerWatts > 0)
                        batLbl = "↓ " + d.PowerWatts + " Вт";
                }
                else if (!d.Ok)
                {
                    batSub = d.Error;
                }

                string netVal = d.Ok ? d.NetName : "—";
                string netLbl = d.Ok ? (d.NetOnline ? (d.NetBackup ? "Резерв" : "Интернет") : "Нет сети") : "Интернет";
                string netCol = !d.Ok || !d.NetOnline ? "Attention" : (d.NetBackup ? "Warning" : "Default");

                string footerTxt = d.Ok
                    ? ((!d.GridOn && !string.IsNullOrEmpty(d.EstTime))
                        ? ("Осталось " + d.EstTime + " · " + d.UpdatedAt)
                        : (d.BatStatus == 1 && d.PowerWatts > 0
                            ? ("Заряд ↑ " + d.PowerWatts + " Вт · " + d.UpdatedAt)
                            : ("Обновлено в " + d.UpdatedAt)))
                    : d.Error;

                var payload = new Dictionary<string, object>
                {
                    { "homeName", d.HomeName },
                    { "stationName", d.StationName },
                    { "gridTitle", gridLbl },
                    { "gridValue", gridVal },
                    { "gridColor", gridCol },
                    { "batLabel", batLbl },
                    { "batValue", batVal },
                    { "batColor", batCol },
                    { "batSub", batSub },
                    { "netLabel", netLbl },
                    { "netName", netVal },
                    { "netColor", netCol },
                    { "footerText", footerTxt },
                    { "updatedAt", d.UpdatedAt }
                };

                string templateKey = TemplateVersion + ":" + w.Size;
                string dataJson = JsonSerializer.Serialize(payload);

                bool needTemplate = !string.Equals(w.SentTemplateKey, templateKey, StringComparison.Ordinal);
                bool dataChanged = !string.Equals(w.LastDataJson, dataJson, StringComparison.Ordinal);

                if (!needTemplate && !dataChanged)
                    return;

                var opts = new WidgetUpdateRequestOptions(w.Id)
                {
                    Data = dataJson
                };
                if (needTemplate)
                {
                    opts.Template = (w.Size == WidgetSize.Small) ? SmallTemplateJson : MediumTemplateJson;
                    opts.CustomState = templateKey;
                }
                WidgetManager.GetDefault().UpdateWidget(opts);
                w.SentTemplateKey = templateKey;
                w.LastDataJson = dataJson;
            }
            catch (Exception ex)
            {
                Program.Log("PushUpdate EX: " + ex.Message);
            }
        }

        private const string SmallTemplateJson = @"{
  ""type"": ""AdaptiveCard"",
  ""$schema"": ""http://adaptivecards.io/schemas/adaptive-card.json"",
  ""version"": ""1.5"",
  ""verticalContentAlignment"": ""Center"",
  ""body"": [
    {
      ""type"": ""ColumnSet"",
      ""spacing"": ""None"",
      ""columns"": [
        {
          ""type"": ""Column"",
          ""width"": 1,
          ""verticalContentAlignment"": ""Center"",
          ""items"": [
            { ""type"": ""TextBlock"", ""text"": ""${gridValue}"", ""size"": ""Medium"", ""weight"": ""Bolder"", ""color"": ""${gridColor}"", ""wrap"": false, ""maxLines"": 1, ""spacing"": ""None"" },
            { ""type"": ""TextBlock"", ""text"": ""${gridTitle}"", ""size"": ""Small"", ""isSubtle"": true, ""wrap"": false, ""maxLines"": 1, ""spacing"": ""None"" }
          ]
        },
        {
          ""type"": ""Column"",
          ""width"": 1,
          ""verticalContentAlignment"": ""Center"",
          ""items"": [
            { ""type"": ""TextBlock"", ""text"": ""${batValue}"", ""size"": ""Medium"", ""weight"": ""Bolder"", ""color"": ""${batColor}"", ""horizontalAlignment"": ""Center"", ""wrap"": false, ""maxLines"": 1, ""spacing"": ""None"" },
            { ""type"": ""TextBlock"", ""text"": ""${batLabel}"", ""size"": ""Small"", ""isSubtle"": true, ""horizontalAlignment"": ""Center"", ""wrap"": false, ""maxLines"": 1, ""spacing"": ""None"" }
          ]
        },
        {
          ""type"": ""Column"",
          ""width"": 1,
          ""verticalContentAlignment"": ""Center"",
          ""items"": [
            { ""type"": ""TextBlock"", ""text"": ""${netName}"", ""size"": ""Medium"", ""weight"": ""Bolder"", ""color"": ""${netColor}"", ""horizontalAlignment"": ""Right"", ""wrap"": false, ""maxLines"": 1, ""spacing"": ""None"" },
            { ""type"": ""TextBlock"", ""text"": ""${netLabel}"", ""size"": ""Small"", ""isSubtle"": true, ""horizontalAlignment"": ""Right"", ""wrap"": false, ""maxLines"": 1, ""spacing"": ""None"" }
          ]
        }
      ]
    },
    {
      ""type"": ""TextBlock"",
      ""text"": ""${footerText}"",
      ""size"": ""Small"",
      ""isSubtle"": true,
      ""horizontalAlignment"": ""Center"",
      ""wrap"": false,
      ""spacing"": ""Medium"",
      ""maxLines"": 1
    }
  ]
}";

        private const string MediumTemplateJson = @"{
  ""type"": ""AdaptiveCard"",
  ""$schema"": ""http://adaptivecards.io/schemas/adaptive-card.json"",
  ""version"": ""1.5"",
  ""verticalContentAlignment"": ""Center"",
  ""body"": [
    {
      ""type"": ""ColumnSet"",
      ""columns"": [
        {
          ""type"": ""Column"",
          ""width"": ""stretch"",
          ""items"": [
            { ""type"": ""TextBlock"", ""text"": ""${homeName}"", ""size"": ""Medium"", ""weight"": ""Bolder"", ""maxLines"": 1 }
          ]
        },
        {
          ""type"": ""Column"",
          ""width"": ""auto"",
          ""items"": [
            { ""type"": ""TextBlock"", ""text"": ""${updatedAt}"", ""size"": ""Small"", ""isSubtle"": true }
          ]
        }
      ]
    },
    {
      ""type"": ""ColumnSet"",
      ""spacing"": ""Medium"",
      ""columns"": [
        {
          ""type"": ""Column"",
          ""width"": ""stretch"",
          ""items"": [
            { ""type"": ""TextBlock"", ""text"": ""${gridValue}"", ""size"": ""ExtraLarge"", ""weight"": ""Bolder"", ""color"": ""${gridColor}"", ""spacing"": ""None"" },
            { ""type"": ""TextBlock"", ""text"": ""${gridTitle}"", ""size"": ""Small"", ""isSubtle"": true, ""spacing"": ""None"" }
          ]
        },
        {
          ""type"": ""Column"",
          ""width"": ""stretch"",
          ""items"": [
            { ""type"": ""TextBlock"", ""text"": ""${batValue}"", ""size"": ""ExtraLarge"", ""weight"": ""Bolder"", ""color"": ""${batColor}"", ""horizontalAlignment"": ""Center"", ""spacing"": ""None"" },
            { ""type"": ""TextBlock"", ""text"": ""${stationName}"", ""size"": ""Small"", ""isSubtle"": true, ""horizontalAlignment"": ""Center"", ""spacing"": ""None"" },
            { ""type"": ""TextBlock"", ""text"": ""${batSub}"", ""size"": ""Small"", ""isSubtle"": true, ""horizontalAlignment"": ""Center"", ""spacing"": ""None"", ""maxLines"": 1 }
          ]
        },
        {
          ""type"": ""Column"",
          ""width"": ""stretch"",
          ""items"": [
            { ""type"": ""TextBlock"", ""text"": ""${netName}"", ""size"": ""ExtraLarge"", ""weight"": ""Bolder"", ""color"": ""${netColor}"", ""horizontalAlignment"": ""Right"", ""spacing"": ""None"" },
            { ""type"": ""TextBlock"", ""text"": ""${netLabel}"", ""size"": ""Small"", ""isSubtle"": true, ""horizontalAlignment"": ""Right"", ""spacing"": ""None"" }
          ]
        }
      ]
    }
  ],
  ""actions"": [
    { ""type"": ""Action.Execute"", ""title"": ""Обновить"", ""verb"": ""refresh"" }
  ]
}";

        private static string GetStr(JsonElement el, string key, string defVal)
        {
            if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString() ?? defVal;
            return defVal;
        }

        private static bool GetBool(JsonElement el, string key, bool defVal)
        {
            if (el.TryGetProperty(key, out var v))
            {
                if (v.ValueKind == JsonValueKind.True) return true;
                if (v.ValueKind == JsonValueKind.False) return false;
            }
            return defVal;
        }

        private static int GetInt(JsonElement el, string key, int defVal)
        {
            if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number)
            {
                if (v.TryGetInt32(out int i)) return i;
                if (v.TryGetDouble(out double d)) return (int)Math.Round(d);
            }
            return defVal;
        }

        private static double GetDbl(JsonElement el, string key, double defVal)
        {
            if (el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d))
                return d;
            return defVal;
        }
    }
}
