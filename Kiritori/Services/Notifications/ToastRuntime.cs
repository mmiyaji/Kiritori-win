using System;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Kiritori.Services.Logging;

namespace Kiritori.Services.Notifications
{
    internal static class ToastRuntime
    {
        // Notifications are part of the application dependency set (including
        // Costura in portable packaging), not an independently installed tool.
        // Normal exact assembly binding; never load legacy external DLL paths.
        public static bool EnsureAvailable(IWin32Window owner, bool promptToInstall)
        {
            try { return CheckBuiltInDependency(); }
            catch (Exception ex)
            {
                Log.Warn("Built-in toast dependency unavailable: " + ex.GetType().Name, "Notifications");
                return false; // Caller retains balloon fallback.
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool CheckBuiltInDependency()
        {
            // Keep the type reference behind the try boundary even if loading
            // a damaged install raises a JIT-time dependency binding exception.
            var builder = new CommunityToolkit.WinUI.Notifications.ToastContentBuilder().AddText("Kiritori");
            return builder.GetToastContent() != null;
        }
    }
}
