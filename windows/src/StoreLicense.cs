using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
#if STORE
using Windows.Services.Store;
#endif

namespace CamFinder
{
    /// <summary>
    /// Trial + full version, sold through the Microsoft Store: TotalCamFinder is a paid app with a 7-day free trial set in
    /// Partner Center. The Store keeps the trial per Microsoft account, so reinstalling doesn't restart it.
    /// After the trial the free version still finds cameras, opens them in the browser, pings and shows reset help;
    /// buying unlocks everything for good.
    ///
    /// Not installed from a package (the classic TotalCamFinderSetup.exe, Grigore's own copy) = full.
    /// The test-signed package (publisher CN=LutonAppsTest) = full, so it can be tested before the Store.
    /// The Store calls are compiled only into the real app (STORE symbol); tests build without them.
    /// </summary>
    public static class StoreLicense
    {
        public enum State { Full, Trial, Free }

        public static State Current = State.Full;
        public static int TrialDaysLeft;
        public static string Price = "";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetCurrentPackageFullName(ref int length, StringBuilder name);

        /// <summary>Full name of this app's package, or null when it runs without one (classic installer).</summary>
        public static string PackageName()
        {
            try
            {
                int len = 0;
                if (GetCurrentPackageFullName(ref len, null) == 15700) return null;   // APPMODEL_ERROR_NO_PACKAGE
                var sb = new StringBuilder(len);
                return GetCurrentPackageFullName(ref len, sb) == 0 ? sb.ToString() : null;
            }
            catch { return null; }   // older Windows without packages
        }

        public static bool Allowed { get { return Current != State.Free; } }

        public static string StatusText
        {
            get
            {
                switch (Current)
                {
                    case State.Trial: return "Trial: " + TrialDaysLeft + " day" + (TrialDaysLeft == 1 ? "" : "s") + " left";
                    case State.Free: return "Free version";
                    default: return "";
                }
            }
        }

        /// <summary>Read the Store license (call from a background thread). Safe to call again later.</summary>
        public static void Refresh(IntPtr hwnd)
        {
#if STORE
            if (PackageName() == null) { Current = State.Full; return; }
            try
            {
                if (Windows.ApplicationModel.Package.Current.Id.Publisher.IndexOf("LutonAppsTest", StringComparison.OrdinalIgnoreCase) >= 0)
                { Current = State.Full; return; }
            }
            catch { }
            try
            {
                var ctx = StoreContext.GetDefault();
                InitWindow(ctx, hwnd);
                StoreAppLicense lic = ctx.GetAppLicenseAsync().AsTask().Result;
                if (lic.IsActive && !lic.IsTrial) Current = State.Full;
                else if (lic.IsActive && lic.IsTrial)
                {
                    Current = State.Trial;
                    TrialDaysLeft = Math.Max(1, (int)Math.Ceiling(lic.TrialTimeRemaining.TotalDays));
                }
                else Current = State.Free;
                try
                {
                    var pr = ctx.GetStoreProductForCurrentAppAsync().AsTask().Result;
                    if (pr.Product != null) Price = pr.Product.Price.FormattedPrice ?? "";
                }
                catch { }
            }
            catch { Current = State.Full; }   // Store unreachable: never lock a paying user out because of that
#else
            Current = State.Full;
#endif
        }

        /// <summary>Show the Store's purchase window. Returns a message for the user, or null when bought.</summary>
        public static async Task<string> Buy(IntPtr hwnd)
        {
#if STORE
            try
            {
                var ctx = StoreContext.GetDefault();
                InitWindow(ctx, hwnd);
                var pr = await ctx.GetStoreProductForCurrentAppAsync();
                if (pr.Product == null) return "The Microsoft Store couldn't find TotalCamFinder right now. Check the internet and try again.";
                var r = await pr.Product.RequestPurchaseAsync();
                if (r.Status == StorePurchaseStatus.Succeeded || r.Status == StorePurchaseStatus.AlreadyPurchased)
                {
                    Current = State.Full;
                    return null;
                }
                if (r.Status == StorePurchaseStatus.NotPurchased) return "";
                return "The purchase didn't go through (" + r.Status + "). Please try again.";
            }
            catch (Exception ex) { return "The Microsoft Store isn't available: " + ex.Message; }
#else
            await Task.Delay(0);
            return "This copy is already the full version.";
#endif
        }

#if STORE
        [ComImport, Guid("3E68D4BD-7135-4D10-8018-9FB6D9F33FA1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IInitializeWithWindow { void Initialize(IntPtr hwnd); }

        // A desktop app must tell the Store which window owns its dialogs.
        static void InitWindow(StoreContext ctx, IntPtr hwnd)
        {
            try { if (hwnd != IntPtr.Zero) ((IInitializeWithWindow)(object)ctx).Initialize(hwnd); } catch { }
        }
#endif
    }
}
