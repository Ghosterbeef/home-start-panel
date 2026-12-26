using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Windows.Widgets.Providers;
using WinRT;

namespace HomeStartPanelWidget
{
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("00000001-0000-0000-C000-000000000046")]
    internal interface IClassFactory
    {
        [PreserveSig]
        int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);

        [PreserveSig]
        int LockServer(bool fLock);
    }

    internal sealed class WidgetProviderFactory<T> : IClassFactory where T : IWidgetProvider, new()
    {
        private const int CLASS_E_NOAGGREGATION = unchecked((int)0x80040110);
        private const int E_NOINTERFACE = unchecked((int)0x80004002);
        private static readonly Guid IID_IUnknown = new Guid("00000000-0000-0000-C000-000000000046");

        public int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            if (pUnkOuter != IntPtr.Zero)
                return CLASS_E_NOAGGREGATION;

            try
            {
                if (riid == typeof(IWidgetProvider).GUID || riid == typeof(T).GUID || riid == IID_IUnknown)
                {
                    var provider = new T();
                    ppvObject = MarshalInterface<IWidgetProvider>.FromManaged(provider);
                    return 0; // S_OK
                }
            }
            catch (Exception ex)
            {
                Program.Log("CreateInstance EX: " + ex);
            }
            return E_NOINTERFACE;
        }

        public int LockServer(bool fLock) => 0;
    }

    internal static class Program
    {
        public static readonly Guid ProviderClsid = new Guid("6F8A4D2E-9C1B-4E7A-8B3D-5A2F1C9E4B70");
        private const uint CLSCTX_LOCAL_SERVER = 4;
        private const uint REGCLS_MULTIPLEUSE = 1;

        [DllImport("ole32.dll", PreserveSig = true)]
        private static extern int CoRegisterClassObject(
            [MarshalAs(UnmanagedType.LPStruct)] Guid rclsid,
            [MarshalAs(UnmanagedType.IUnknown)] object pUnk,
            uint dwClsContext,
            uint flags,
            out uint lpdwRegister);

        [DllImport("ole32.dll", PreserveSig = true)]
        private static extern int CoRevokeClassObject(uint dwRegister);

        internal static void Log(string msg)
        {
            try
            {
                string logDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "AppData", "Local", "Programs", "HomeDashboardPanel");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(
                    Path.Combine(logDir, "widget_provider.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg + Environment.NewLine);
            }
            catch { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            Log("Start args=" + string.Join(" ", args));
            uint cookie = 0;
            try
            {
                ComWrappersSupport.InitializeComWrappers();

                var factory = new WidgetProviderFactory<HomeWidgetProvider>();
                int hr = CoRegisterClassObject(ProviderClsid, factory, CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE, out cookie);
                if (hr < 0)
                {
                    Log("CoRegisterClassObject failed HR=0x" + hr.ToString("X8"));
                    Marshal.ThrowExceptionForHR(hr);
                }
                Log("COM class registered, cookie=" + cookie);

                // Recover any already-pinned widgets so updates work right after process spin-up
                HomeWidgetProvider.RecoverExistingWidgets();

                using (var stopEvent = HomeWidgetProvider.EmptyWidgetListEvent)
                {
                    // Wait until all widgets are deleted (or stay alive if launched by COM for activation)
                    stopEvent.WaitOne();
                }
            }
            catch (Exception ex)
            {
                Log("Main EX: " + ex);
            }
            finally
            {
                if (cookie != 0)
                    CoRevokeClassObject(cookie);
                HomeWidgetProvider.Shutdown();
                Log("Exit");
            }
        }
    }
}
