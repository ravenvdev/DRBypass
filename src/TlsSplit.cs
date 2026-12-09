using System;
using System.Collections.Generic;
using System.Text;

namespace DRBypass
{
    /// <summary>
    /// TLS ClientHello kaydini SNI'nin ortasindan ikiye boler. Sonuc gecerli TLS'tir
    /// (RFC 8446 el sikisma mesajlarinin kayitlara bolunmesine izin verir), ama
    /// SNI'yi tek pakette arayan DPI alan adini goremez.
    /// </summary>
    internal static class TlsSplit
    {
        public const int RecordHeader = 5;

        /// <summary>Bufferin basinda tam bir TLS handshake kaydi varsa toplam kayit boyunu doner, yoksa -1.</summary>
        public static int FullRecordLength(byte[] buf, int len)
        {
            if (len < RecordHeader || buf[0] != 0x16 || buf[1] != 0x03) return -1;
            return RecordHeader + ((buf[3] << 8) | buf[4]);
        }

        public static bool LooksLikeTls(byte[] buf, int len) => len >= 3 && buf[0] == 0x16 && buf[1] == 0x03;

        /// <summary>Gonderilecek parcalari doner. Bolunemiyorsa tek parca doner.</summary>
        public static List<ArraySegment<byte>> Split(byte[] buf, int len, string host)
        {
            var parts = new List<ArraySegment<byte>>();
            int total = FullRecordLength(buf, len);
            if (total < 0 || total > len || total - RecordHeader < 2)
            {
                parts.Add(new ArraySegment<byte>(buf, 0, len));
                return parts;
            }

            int bodyLen = total - RecordHeader;
            int cut = bodyLen / 2;
            if (!string.IsNullOrEmpty(host))
            {
                int pos = IndexOf(buf, RecordHeader, total, Encoding.ASCII.GetBytes(host.ToLowerInvariant()));
                if (pos > 0) cut = (pos - RecordHeader) + Math.Max(1, host.Length / 2);
            }
            if (cut <= 0 || cut >= bodyLen) cut = bodyLen / 2;

            var r1 = new byte[RecordHeader + cut];
            Buffer.BlockCopy(buf, 0, r1, 0, 3);
            r1[3] = (byte)(cut >> 8);
            r1[4] = (byte)cut;
            Buffer.BlockCopy(buf, RecordHeader, r1, RecordHeader, cut);

            int rest = bodyLen - cut;
            int tail = len - total; // ayni okumada gelen sonraki baytlar
            var r2 = new byte[RecordHeader + rest + tail];
            Buffer.BlockCopy(buf, 0, r2, 0, 3);
            r2[3] = (byte)(rest >> 8);
            r2[4] = (byte)rest;
            Buffer.BlockCopy(buf, RecordHeader + cut, r2, RecordHeader, rest);
            if (tail > 0) Buffer.BlockCopy(buf, total, r2, RecordHeader + rest, tail);

            parts.Add(new ArraySegment<byte>(r1));
            parts.Add(new ArraySegment<byte>(r2));
            return parts;
        }

        private static int IndexOf(byte[] hay, int from, int to, byte[] needle)
        {
            if (needle.Length == 0) return -1;
            for (int i = from; i <= to - needle.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }
    }
}
