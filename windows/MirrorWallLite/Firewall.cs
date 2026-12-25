using System.Runtime.InteropServices;

namespace MirrorWall;

internal static class Firewall
{
    // Read-only, on a worker thread. NET_FW_RULE_DIR_IN = 1, BLOCK = 0, ALLOW = 1.
    public static bool? Allowed(string executable)
    {
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type == null) return null;
            dynamic policy = Activator.CreateInstance(type)!;
            bool allow = false;
            foreach (dynamic rule in policy.Rules)
            {
                try
                {
                    if (!(bool)rule.Enabled || (int)rule.Direction != 1) continue;
                    if (rule.ApplicationName is not string path) continue;
                    path = Environment.ExpandEnvironmentVariables(path.Trim('"'));
                    if (!string.Equals(path, executable, StringComparison.OrdinalIgnoreCase)) continue;
                    if ((int)rule.Action == 0) return false;
                    if ((int)rule.Action == 1) allow = true;
                }
                finally { Marshal.ReleaseComObject((object)rule); }
            }
            return allow;
        }
        catch (Exception) { return null; } // Policy access isn't required to mirror.
    }
}
