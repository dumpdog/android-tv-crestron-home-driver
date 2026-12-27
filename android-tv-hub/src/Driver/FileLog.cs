using System;
using System.IO;
using System.Text;
using AndroidTvRemote.Pairing;

namespace AndroidTvHubDriver
{
    internal static class FileLog
    {
        private const int MaxBytes = 32 * 1024;
        private static readonly object Gate = new object();

        public static string LogPath { get { return Path.Combine(SharedPairingPaths.BaseDirectory, "hub.log"); } }
        public static string StartupPath { get { return Path.Combine(SharedPairingPaths.BaseDirectory, "hub-startup.log"); } }

        public static void Append(string message)
        {
            WriteCapped(LogPath, message);
        }

        public static void Startup(string message)
        {
            WriteCapped(StartupPath, message);
        }

        private static void WriteCapped(string path, string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(SharedPairingPaths.BaseDirectory);
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + "\n";
                    string existing = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
                    string combined = existing + line;
                    if (combined.Length > MaxBytes)
                    {
                        int cut = combined.IndexOf('\n', combined.Length - (MaxBytes * 3 / 4));
                        combined = cut > 0 ? combined.Substring(cut + 1) : combined.Substring(combined.Length - (MaxBytes * 3 / 4));
                    }
                    File.WriteAllText(path, combined, new UTF8Encoding(false));
                }
                catch { }
            }
        }
    }
}
