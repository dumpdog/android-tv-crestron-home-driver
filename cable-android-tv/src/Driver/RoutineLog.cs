// Routine ErrorLog.Notice tracing, compiled out entirely (calls AND their
// argument/string-interpolation work) unless ROUTINE_LOGGING is defined.
// Default ON for normal dev builds (see Driver.csproj);
// build with -p:RoutineLogging=false for a quiet release build.
// ErrorLog.Exception calls are never routed through here: real failures
// always log.

using System.Diagnostics;

namespace AndroidTvRadDriver
{
    internal static class RoutineLog
    {
        [Conditional("ROUTINE_LOGGING")]
        public static void Notice(string message)
        {
            Crestron.SimplSharp.ErrorLog.Notice(message);
        }
    }
}
