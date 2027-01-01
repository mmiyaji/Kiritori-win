using System;
using System.Threading.Tasks;
using Kiritori.Services.Updates;
using Windows.Services.Store;
using Xunit;

namespace Kiritori.Tests.Services
{
    public class StoreAppUpdateTests
    {
        [Fact]
        public async Task CheckRequiresOwnerWindow()
        {
            var exception = await Assert.ThrowsAsync<ArgumentException>(() => StoreAppUpdate.CheckAsync(IntPtr.Zero));
            Assert.Equal("owner", exception.ParamName);
        }

        [Theory]
        [InlineData(StorePackageUpdateState.Completed, StorePackageUpdateState.Completed, StorePackageUpdateState.Completed)]
        [InlineData(StorePackageUpdateState.Canceled, StorePackageUpdateState.Pending, StorePackageUpdateState.Canceled)]
        [InlineData(StorePackageUpdateState.OtherError, StorePackageUpdateState.Completed, StorePackageUpdateState.OtherError)]
        [InlineData(StorePackageUpdateState.Completed, StorePackageUpdateState.Canceled, StorePackageUpdateState.Canceled)]
        [InlineData(StorePackageUpdateState.Completed, StorePackageUpdateState.ErrorWiFiRequired, StorePackageUpdateState.ErrorWiFiRequired)]
        public void ReportsOverallAndIndividualPackageOutcomes(
            StorePackageUpdateState overallState, StorePackageUpdateState packageState, StorePackageUpdateState expected)
        {
            var statuses = new[] { new StorePackageUpdateStatus { PackageUpdateState = packageState } };

            Assert.Equal(expected, StoreAppUpdate.GetInstallState(overallState, statuses));
        }

        [Fact]
        public void ReportsPackageFailureWhenEarlierPackageWasCanceled()
        {
            var statuses = new[]
            {
                new StorePackageUpdateStatus { PackageUpdateState = StorePackageUpdateState.Canceled },
                new StorePackageUpdateStatus { PackageUpdateState = StorePackageUpdateState.ErrorLowBattery }
            };

            Assert.Equal(StorePackageUpdateState.ErrorLowBattery,
                StoreAppUpdate.GetInstallState(StorePackageUpdateState.Completed, statuses));
        }
    }
}
