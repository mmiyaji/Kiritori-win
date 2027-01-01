using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Services.Store;

namespace Kiritori.Services.Updates
{
    internal sealed class StoreAppUpdate
    {
        [ComImport]
        [Guid("3E68D4BD-7135-4D10-8018-9FB6D9F33FA1")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IInitializeWithWindow
        {
            void Initialize(IntPtr hwnd);
        }

        private readonly StoreContext context;
        private readonly IReadOnlyList<StorePackageUpdate> updates;

        private StoreAppUpdate(StoreContext context, IReadOnlyList<StorePackageUpdate> updates)
        {
            this.context = context;
            this.updates = updates;
        }

        // Call on the UI thread that owns the window.
        internal static async Task<StoreAppUpdate> CheckAsync(IntPtr owner)
        {
            if (owner == IntPtr.Zero)
                throw new ArgumentException("The Store context requires an owner window.", nameof(owner));

            var context = StoreContext.GetDefault();
            ((IInitializeWithWindow)(object)context).Initialize(owner);
            using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
            {
                try
                {
                    var updates = await context.GetAppAndOptionalStorePackageUpdatesAsync().AsTask(timeout.Token);
                    return updates.Count == 0 ? null : new StoreAppUpdate(context, updates);
                }
                catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
                {
                    throw new TimeoutException("The Microsoft Store update service did not respond in time.", ex);
                }
            }
        }

        // Call on the UI thread so Windows can display its Store consent dialogs.
        internal async Task<StorePackageUpdateState> InstallAsync()
        {
            try
            {
                var result = await context.RequestDownloadAndInstallStorePackageUpdatesAsync(updates).AsTask();
                return GetInstallState(result.OverallState, result.StorePackageUpdateStatuses);
            }
            catch (OperationCanceledException)
            {
                return StorePackageUpdateState.Canceled;
            }
        }

        internal static StorePackageUpdateState GetInstallState(
            StorePackageUpdateState overallState, IEnumerable<StorePackageUpdateStatus> packageStatuses)
        {
            if (overallState != StorePackageUpdateState.Completed)
                return overallState;

            var finalState = overallState;
            foreach (var status in packageStatuses)
            {
                switch (status.PackageUpdateState)
                {
                    case StorePackageUpdateState.Completed:
                        break;
                    case StorePackageUpdateState.Canceled:
                        finalState = StorePackageUpdateState.Canceled;
                        break;
                    default:
                        return status.PackageUpdateState;
                }
            }

            return finalState;
        }
    }
}
