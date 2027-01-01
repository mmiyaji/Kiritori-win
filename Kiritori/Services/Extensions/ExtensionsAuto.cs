using System;
using System.Linq;
using System.Windows.Forms;
using Kiritori.Services.Logging;
using Kiritori.Helpers;

namespace Kiritori.Services.Extensions
{
    internal static class ExtensionsAuto
    {
        /// <summary>
        /// 指定IDの拡張を未導入なら導入（必要なら確認ダイアログ）。
        /// </summary>
        public static bool TryEnsure(string id, IWin32Window owner = null, bool prompt = true, bool throwOnDecline = false)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            if (ExtensionsManager.IsInstalled(id) && !ExtensionsManager.RequiresSecurityUpgrade(id)) return ExtensionsManager.IsEnabled(id);
            if (ExtensionsManager.IsExplicitlyDisabled(id)) return false;

            // if (Helpers.PackagedHelper.IsPackaged())
            //     throw new NotSupportedException(SR.T("Extensions.InstallDialog.NotSupported", "Extension installation is not supported in packaged mode."));

            var manifest = ExtensionsManager.LoadRepoManifests()
                                            .FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            if (manifest == null)
            {
                Log.Warn($"[AutoInstall] Manifest not found: {id}", "Extensions");
                return false;
            }

            try
            {
                if (prompt)
                {
                    if (!ExtDownloadDialog.Run(owner, manifest))
                    {
                        if (throwOnDecline) throw new OperationCanceledException("Module installation was not completed.");
                        return false;
                    }
                }
                else ExtensionsManager.Install(manifest);
                Log.Info($"[AutoInstall] Installed: {manifest.Id} {manifest.Version}", "Extensions");
                return true;
            }
            catch (OperationCanceledException) { if (throwOnDecline) throw; return false; }
            catch (Exception ex)
            {
                Log.Error($"[AutoInstall] Install failed: {manifest.Id} ({ex.Message})", "Extensions");
                MessageBox.Show(owner, SR.T("Extensions.InstallDialog.InstallFailed", "Installation failed:") + "\n" + ex.Message,
                    "Kiritori Extensions", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
    }
}
