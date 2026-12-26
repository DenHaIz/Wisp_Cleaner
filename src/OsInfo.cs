using System;
using Microsoft.Win32;

namespace Wisp
{
    /// <summary>The Windows this runs on (Environment.OSVersion without a manifest entry says 9200).</summary>
    static class OsInfo
    {
        /// <summary>Build number (19045, 22631, 26200…); 0 when unknown.</summary>
        public static readonly int Build = ReadBuild();

        static int ReadBuild()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    int b;
                    if (k != null && int.TryParse(Convert.ToString(k.GetValue("CurrentBuildNumber")), out b)) return b;
                }
            }
            catch { }
            return 0;
        }
    }
}
