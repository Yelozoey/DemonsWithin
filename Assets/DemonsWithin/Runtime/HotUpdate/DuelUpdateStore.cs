using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace DemonsWithin
{
    internal sealed class DuelUpdateStore
    {
        internal const string PackageName = "DuelLive";
        internal const string AssemblyName = "DemonsWithin.Live.dll";
        internal const string TacticsConfigName = "DuelLive.Tactics.json";
        internal const string TacticsScriptName = "DuelLive.Tactics.lua";
        internal const string ArtworkAddress = "MainMenuInterface";
        private const string BaseFormat = "win64-1";
        private const int ManifestLimit = 4 * 1024 * 1024;
        private const long FileLimit = 1024L * 1024 * 1024;
        private const int BufferSize = 128 * 1024;
        private static readonly Regex ReleaseName = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,47}\z");
        private static readonly Regex FileName = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,119}\z");
        private static readonly Regex Digest = new(@"\A[0-9a-f]{64}\z");
        private static readonly HttpClient Lan = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });
        private static readonly HttpClient Secure = new(new HttpClientHandler { AllowAutoRedirect = false });

        [Serializable] internal sealed class Configuration
        {
            public string endpoint, modulus, exponent;
        }

        [Serializable] private sealed class Envelope
        {
            public string payload, signature;
        }

        [Serializable] internal sealed class Release
        {
            public int schema, sequence;
            public string baseFormat, version, assetVersion;
            public Entry[] files;
        }

        [Serializable] internal sealed class Entry
        {
            public string name, sha256;
            public long size;
        }

        internal sealed class Candidate
        {
            internal Release Release;
            internal byte[] SignedManifest;
            internal string Directory;
            internal int Downloads;
            internal long DownloadBytes;

            internal string ListedPath(string name) => Array.Exists(Release.files, file => file.name == name)
                ? Path.Combine(Directory, name)
                : null;
        }

        private readonly string root;
        internal string UnpackRoot => Path.Combine(root, "YooAsset", PackageName);

        private readonly Uri server;
        private readonly RSAParameters publicKey;

        internal DuelUpdateStore(string root, Configuration config)
        {
            this.root = root;
            if (!Uri.TryCreate(config.endpoint, UriKind.Absolute, out server) ||
                !string.IsNullOrEmpty(server.UserInfo) || server.AbsolutePath != "/" ||
                server.Query.Length != 0 || server.Fragment.Length != 0 ||
                (server.Scheme != "https" && (server.Scheme != "http" || !IsLan(server))))
                throw new ArgumentException("Invalid update server URL.");
            publicKey = new RSAParameters
            {
                Modulus = Convert.FromBase64String(config.modulus), Exponent = Convert.FromBase64String(config.exponent)
            };
        }

        internal Candidate ReadActive()
        {
            string path = Path.Combine(root, "active.json");
            if (!File.Exists(path))
                return null;
            if (new FileInfo(path).Length > ManifestLimit)
                throw new InvalidDataException("Cached update manifest is too large.");
            return Parse(File.ReadAllBytes(path));
        }

        internal bool Validate(Candidate candidate)
        {
            foreach (Entry file in candidate.Release.files)
                if (!Matches(Path.Combine(candidate.Directory, file.name), file))
                    return false;
            return true;
        }

        internal async Task<Candidate> Fetch(Candidate active, bool full, Action<int, int> progress, CancellationToken cancellation)
        {
            byte[] data;
            using (var output = new MemoryStream())
            {
                await Download("channel/current.json", output, ManifestLimit, cancellation).ConfigureAwait(false);
                data = output.ToArray();
            }
            Candidate next = Parse(data);
            if (active != null && next.Release.sequence < active.Release.sequence)
                throw new InvalidDataException("Update sequence went backwards.");
            if (!full && active != null && next.Release.sequence == active.Release.sequence)
            {
                if (!CryptographicOperations.FixedTimeEquals(next.SignedManifest, active.SignedManifest))
                    throw new InvalidDataException("The same release sequence contains different data.");
                if (Validate(active))
                    return active;
            }

            string objects = Path.Combine(root, "objects");
            Directory.CreateDirectory(objects);
            Directory.CreateDirectory(next.Directory);
            int done = 0;
            foreach (Entry file in next.Release.files)
            {
                cancellation.ThrowIfCancellationRequested();
                string blob = Path.Combine(objects, file.sha256);
                if (full || !Matches(blob, file))
                {
                    string temporary = blob + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (var output = File.Create(temporary))
                            await Download("objects/" + file.sha256, output, file.size, cancellation).ConfigureAwait(false);
                        if (!Matches(temporary, file))
                            throw new InvalidDataException($"Invalid update file: {file.name}");
                        Replace(temporary, blob);
                        next.Downloads++;
                        next.DownloadBytes += file.size;
                    }
                    finally
                    {
                        File.Delete(temporary);
                    }
                }
                string destination = Path.Combine(next.Directory, file.name);
                if (!Matches(destination, file))
                {
                    string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.Copy(blob, temporary);
                        Replace(temporary, destination);
                    }
                    finally
                    {
                        File.Delete(temporary);
                    }
                }
                progress(++done, next.Release.files.Length);
            }
            return next;
        }

        internal void Activate(Candidate candidate)
        {
            string path = Path.Combine(root, "active.json");
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, candidate.SignedManifest);
                Replace(temporary, path);
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        private Candidate Parse(byte[] signed)
        {
            var envelope = JsonUtility.FromJson<Envelope>(Encoding.UTF8.GetString(signed));
            if (envelope == null || envelope.signature == null || envelope.payload == null)
                throw new InvalidDataException("Malformed update envelope.");
            byte[] payload = Convert.FromBase64String(envelope.payload);
            using (var rsa = RSA.Create())
            {
                rsa.ImportParameters(publicKey);
                if (!rsa.VerifyData(payload, Convert.FromBase64String(envelope.signature), HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1))
                    throw new CryptographicException("Invalid update signature.");
            }
            var release = JsonUtility.FromJson<Release>(Encoding.UTF8.GetString(payload));
            if (release == null || release.schema != 1 || release.baseFormat != BaseFormat || release.sequence <= 0 ||
                !ValidReleaseName(release.version) || !ValidReleaseName(release.assetVersion) ||
                release.files == null || release.files.Length is < 3 or > 10000)
                throw new InvalidDataException("Invalid update manifest.");
            var names = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string assetBase = PackageName + "_" + release.assetVersion;
            bool bundle = false;
            foreach (Entry file in release.files)
            {
                if (file == null || !FileName.IsMatch(file.name ?? "") || file.size is <= 0 or > FileLimit ||
                    !Digest.IsMatch(file.sha256 ?? "") || !names.Add(file.name))
                    throw new InvalidDataException("Invalid update file entry.");
                if ((file.name == TacticsConfigName && file.size > 16 * 1024) ||
                    (file.name == TacticsScriptName && file.size > 64 * 1024))
                    throw new InvalidDataException("Duel tactics payload is too large.");
                bundle |= file.name.EndsWith(".bundle", StringComparison.Ordinal);
                if (file.name != AssemblyName && file.name != assetBase + ".bytes" && file.name != assetBase + ".hash" &&
                    file.name != PackageName + ".version" && file.name != "BuiltinCatalog.bytes" &&
                    file.name != TacticsConfigName && file.name != TacticsScriptName &&
                    !file.name.EndsWith(".bundle", StringComparison.Ordinal))
                    throw new InvalidDataException("Unexpected update file.");
            }
            if (!bundle || !names.Contains(assetBase + ".bytes") ||
                !names.Contains(assetBase + ".hash") || !names.Contains(PackageName + ".version") ||
                !names.Contains("BuiltinCatalog.bytes"))
                throw new InvalidDataException("Missing update files.");
            return new Candidate
            {
                Release = release, SignedManifest = signed,
                Directory = Path.Combine(root, "installed", release.sequence.ToString(CultureInfo.InvariantCulture))
            };
        }

        private async Task Download(string path, Stream destination, long limit, CancellationToken cancellation)
        {
            var client = server.Scheme == "https" ? Secure : Lan;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(path.StartsWith("channel/", StringComparison.Ordinal) ? 3500 : 45000);
            using var response = await client.GetAsync(new Uri(server, path), HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > limit)
                throw new InvalidDataException("Update response is larger than expected.");
            using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            byte[] buffer = new byte[BufferSize];
            long received = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false)) != 0)
            {
                received += read;
                if (received > limit)
                    throw new InvalidDataException("Update response is larger than expected.");
                await destination.WriteAsync(buffer, 0, read, deadline.Token).ConfigureAwait(false);
            }
        }

        private static bool Matches(string path, Entry file)
        {
            if (!File.Exists(path) || new FileInfo(path).Length != file.size)
                return false;
            using var stream = File.OpenRead(path);
            using var hash = SHA256.Create();
            return string.Equals(BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", ""), file.sha256,
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool ValidReleaseName(string name) => name != null && ReleaseName.IsMatch(name) && !name.EndsWith(".");

        private static bool IsLan(Uri url)
        {
            if (url.IsLoopback)
                return true;
            if (!IPAddress.TryParse(url.Host, out var address))
                return false;
            byte[] bytes = address.GetAddressBytes();
            return bytes.Length == 4 && (bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
                (bytes[0] == 192 && bytes[1] == 168));
        }

        private static void Replace(string source, string destination)
        {
            if (File.Exists(destination))
                File.Replace(source, destination, null);
            else
                File.Move(source, destination);
        }
    }
}
