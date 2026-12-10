using System.Diagnostics;

namespace Bangumi.Api.Common
{
    /// <summary>Build-gated diagnostics; calls are omitted unless the shared MSBuild switch is enabled.</summary>
    public static class DebugOutput
    {
        [Conditional("BANGUMI_DEBUG_OUTPUT")]
        public static void WriteLine(string message) => Debug.WriteLine(message);

        [Conditional("BANGUMI_DEBUG_OUTPUT")]
        public static void WriteLine(object value) => Debug.WriteLine(value);

        [Conditional("BANGUMI_DEBUG_OUTPUT")]
        public static void WriteLine(string format, params object[] args) => Debug.WriteLine(format, args);
    }
}
