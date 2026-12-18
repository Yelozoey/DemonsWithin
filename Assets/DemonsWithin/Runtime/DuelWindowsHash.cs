#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DemonsWithin
{
    // Mono's managed SHA-256 over a 1 GB base model can outlive a play session.
    // Use Windows CNG on the inference thread, checking cancellation every block.
    internal static class DuelWindowsHash
    {
        private const string Library = "bcrypt.dll";

        [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int BCryptOpenAlgorithmProvider(out IntPtr algorithm, string name, IntPtr provider, uint flags);
        [DllImport(Library)]
        private static extern int BCryptCreateHash(IntPtr algorithm, out IntPtr hash, IntPtr storage, uint size,
            IntPtr key, uint keyLength, uint flags);
        [DllImport(Library)]
        private static extern int BCryptHashData(IntPtr hash, [In] byte[] buffer, int count, uint flags);
        [DllImport(Library)]
        private static extern int BCryptFinishHash(IntPtr hash, [Out] byte[] output, int size, uint flags);
        [DllImport(Library)]
        private static extern int BCryptDestroyHash(IntPtr hash);
        [DllImport(Library)]
        private static extern int BCryptCloseAlgorithmProvider(IntPtr algorithm, uint flags);

        private static void Check(int status)
        {
            if (status != 0) throw new CryptographicException("SHA-256 failed " + status.ToString("X8"));
        }

        internal static string Compute(string path, Func<bool> cancelled)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                FileOptions.SequentialScan);
            var data = new byte[512 * 1024];
            var digest = new byte[32];
            IntPtr algorithm = IntPtr.Zero, hash = IntPtr.Zero;
            try
            {
                Check(BCryptOpenAlgorithmProvider(out algorithm, "SHA256", IntPtr.Zero, 0));
                Check(BCryptCreateHash(algorithm, out hash, IntPtr.Zero, 0, IntPtr.Zero, 0, 0));
                int count;
                while ((count = file.Read(data, 0, data.Length)) > 0)
                {
                    if (cancelled()) throw new OperationCanceledException();
                    Check(BCryptHashData(hash, data, count, 0));
                }
                Check(BCryptFinishHash(hash, digest, digest.Length, 0));
                return BitConverter.ToString(digest).Replace("-", "");
            }
            finally
            {
                if (hash != IntPtr.Zero) BCryptDestroyHash(hash);
                if (algorithm != IntPtr.Zero) BCryptCloseAlgorithmProvider(algorithm, 0);
            }
        }
    }
}
#endif
