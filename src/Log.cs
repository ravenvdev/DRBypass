using System;
using System.IO;

namespace DRBypass
{
    /// <summary>Basit, thread-safe dosya logu. 1 MB'i gecince eski dosyayi .old yapar.</summary>
    internal static class Log
    {
        private static readonly object Gate = new object();
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DRBypass");
        public static readonly string FilePath = Path.Combine(Dir, "log.txt");

        public static void Info(string msg) => Write("INFO", msg);
        public static void Warn(string msg) => Write("WARN", msg);
        public static void Error(string msg) => Write("ERR ", msg);

        private static void Write(string level, string msg)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Dir);
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 1024 * 1024)
                    {
                        string old = FilePath + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {msg}{Environment.NewLine}");
                }
            }
            catch
            {
                // Log yazilamazsa programi durdurma.
            }
        }
    }
}
