using System;
using System.Globalization;
using System.Threading;

namespace Kiritori.Helpers
{
    public static class SR
    {
        public static string T(string key) =>
            SatelliteBootstrapper.GetString(key, CultureInfo.CurrentUICulture) ?? key;

        public static string T(string key, string fallback)
        {
            try
            {
                var value = SatelliteBootstrapper.GetString(key, CultureInfo.CurrentUICulture);
                return string.IsNullOrEmpty(value) ? fallback : value;
            }
            catch { return fallback; }
        }
        // 文字埋め込み（string.Format）
        public static string F(string key, string fallback, params object[] args) =>
            string.Format(CultureInfo.CurrentUICulture, T(key, fallback), args);
        
        public static event System.Action CultureChanged;

        public static void SetCulture(string cultureName)
        {
            var c = SatelliteBootstrapper.EffectiveCulture(cultureName);
            Thread.CurrentThread.CurrentUICulture = c;
            CultureInfo.CurrentUICulture = c;
            CultureChanged?.Invoke();
        }

    }
}
