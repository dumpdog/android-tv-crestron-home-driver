using System;
using System.IO;

namespace AndroidTvRadDriver
{
    // Test-build diagnostics written to a file (the processor's error log drops or
    // delays lines). /user/Data/ThirdParty/AndroidTvRemote/diag.txt, trimmed when large.
    internal static class DiagLog
    {
        private static readonly object Gate = new object();
        private const string FileName = "diag.txt";

        private static bool _reportedFailure;

        // Compiled out (calls and argument work) unless ROUTINE_LOGGING is defined (quiet builds).
        [System.Diagnostics.Conditional("ROUTINE_LOGGING")]
        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    string dir = AndroidTvRemote.Pairing.SharedPairingPaths.BaseDirectory;
                    Directory.CreateDirectory(dir);
                    string path = Path.Combine(dir, FileName);
                    // Plain read + rewrite: append mode is not reliable on the processor's file system.
                    string existing = File.Exists(path) ? File.ReadAllText(path) : "";
                    if (existing.Length > 32768) existing = existing.Substring(existing.Length - 16384); // cap about 32 KB
                    File.WriteAllText(path, existing + DateTime.Now.ToString("HH:mm:ss.fff") + " [" + System.Threading.Thread.CurrentThread.ManagedThreadId + "] " + message + Environment.NewLine);
                }
            }
            catch (Exception ex)
            {
                if (!_reportedFailure)
                {
                    _reportedFailure = true;
                    Crestron.SimplSharp.ErrorLog.Notice("AndroidTV-RAD: diag log failed: " + ex.GetType().Name + " " + ex.Message);
                }
            }
        }
    }
}
