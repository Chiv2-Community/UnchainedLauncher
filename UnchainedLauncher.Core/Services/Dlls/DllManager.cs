using Microsoft.Win32.SafeHandles;
using Semver;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Services.Dlls {
    /// <summary>Only explicitly enabled, registry-backed releases may reach the injector.</summary>
    public sealed class DllManager {
        public const string DefaultDatabaseUrl = "https://raw.githubusercontent.com/Chiv2-Community/C2ModRegistry/refs/heads/main/dll_db";
        public const string DefaultIndexUrl = DefaultDatabaseUrl + "/index.json";
        public const string DefaultPackageListUrl = DefaultDatabaseUrl + "/plugin_list_index.txt";
        public const string DefaultPluginId = "Chiv2-Community/UnchainedPlugin";
        private readonly HttpClient _http;
        private readonly string _root;
        private readonly string _legacyCliRoot;
        private readonly string _cacheRoot;
        private readonly string? _statePath;
        private readonly string? _indexPath;
        private readonly Func<IReadOnlyList<string>> _registryUrls;
        private string? _approvedSources;
        private readonly Dictionary<string, string> _enabled;
        private readonly object _gate = new();
        private bool _defaultPending;
        private readonly Func<bool, IReadOnlyList<UnchainedLauncher.Core.JsonModels.ModMetadata.Release>> _modReleases;
        public IReadOnlyList<DllRelease> Releases { get; private set; } = [];
        public event EventHandler? SelectionChanged;

        public DllManager(string pluginDirectory, string? statePath, HttpClient http,
            Func<IReadOnlyList<UnchainedLauncher.Core.JsonModels.ModMetadata.Release>>? modReleases = null,
            Func<IReadOnlyList<string>>? registryUrls = null, string? cacheDirectory = null) {
            _registryUrls = registryUrls ?? (() => [DefaultDatabaseUrl]);
            _modReleases = _ => modReleases?.Invoke() ?? [];
            var plugins = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pluginDirectory));
            _root = Path.Combine(plugins, "Managed");
            _legacyCliRoot = Path.Combine(plugins, ".dll-managed");
            _cacheRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheDirectory
                ?? Path.Combine(Path.GetDirectoryName(plugins)!, ".cache", "dlls")));
            if (_cacheRoot.Equals(plugins, StringComparison.OrdinalIgnoreCase)
                || _cacheRoot.StartsWith(plugins + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("DLL cache must be outside Plugins.", nameof(cacheDirectory));
            _statePath = statePath;
            _indexPath = statePath == null ? null : statePath + ".index.json";
            _http = http;
            _defaultPending = statePath != null && !File.Exists(statePath);
            var enabled = File.Exists(statePath)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(statePath))
                  ?? throw new InvalidDataException("Invalid DLL selection file.")
                : new Dictionary<string, string>();
            _enabled = new Dictionary<string, string>(enabled, StringComparer.OrdinalIgnoreCase);
            if (_indexPath != null && File.Exists(_indexPath) && File.Exists(_indexPath + ".sources") &&
                File.ReadAllText(_indexPath + ".sources") == SourceSignature()) {
                _approvedSources = SourceSignature();
                Releases = ParseIndex(File.ReadAllText(_indexPath));
                EnableDefault();
            }
        }

        public DllManager(string pluginDirectory, string? statePath, HttpClient http,
            Func<bool, IReadOnlyList<UnchainedLauncher.Core.JsonModels.ModMetadata.Release>> resolvedMods,
            Func<IReadOnlyList<string>>? registryUrls = null, string? cacheDirectory = null)
            : this(pluginDirectory, statePath, http, modReleases: null, registryUrls, cacheDirectory) {
            _modReleases = resolvedMods;
        }

        public static IReadOnlyList<DllRelease> ParseIndex(string json) {
            var entries = JsonSerializer.Deserialize<List<DllRelease>>(json)
                          ?? throw new InvalidDataException("Missing DLL index.");
            return ValidateReleases(entries);
        }

        private static IReadOnlyList<DllRelease> ValidateReleases(IReadOnlyList<DllRelease> entries) {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var release in entries) {
                if (release == null) throw new InvalidDataException("Null DLL release.");
                release.Validate();
                if (!keys.Add(release.Key)) throw new InvalidDataException("Duplicate DLL release.");
            }
            return entries;
        }

        // CLI selections belong to a single request, not the GUI's saved profile.
        public static DllManager CreateForLaunch(string pluginDirectory, IReadOnlyList<DllRelease> catalog,
            IReadOnlyList<DllRelease> selected, HttpClient http,
            Func<IReadOnlyList<UnchainedLauncher.Core.JsonModels.ModMetadata.Release>> modReleases,
            string? cacheDirectory = null) {
            var manager = new DllManager(pluginDirectory, null, http, modReleases, () => [], cacheDirectory) {
                Releases = ValidateReleases(catalog).ToArray(),
                _approvedSources = "[]"
            };
            foreach (var release in selected) manager.SetEnabled(release, true);
            return manager;
        }

        public async Task RefreshAsync() {
            var sources = RegistryUrls();
            var signature = JsonSerializer.Serialize(sources);
            var merged = new Dictionary<string, DllRelease>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources) {
                foreach (var release in await ReadRegistryAsync(source)) {
                    if (merged.TryGetValue(release.Key, out var old) && Canonical(old) != Canonical(release))
                        throw new InvalidDataException($"Conflicting DLL registry records: {release.Key}");
                    merged[release.Key] = release;
                }
            }
            var releases = ValidateReleases(merged.Values.ToArray());
            var json = JsonSerializer.Serialize(releases);
            lock (_gate) {
                if (SourceSignature() != signature) throw new InvalidOperationException("DLL registry settings changed during refresh. Refresh again.");
                // Invalidate the old source marker before replacing the cached approvals.
                if (_indexPath != null) {
                    WriteAtomic(_indexPath + ".sources", "");
                    WriteAtomic(_indexPath, json);
                    WriteAtomic(_indexPath + ".sources", signature);
                }
                Releases = releases;
                _approvedSources = signature;
                EnableDefault();
            }
        }

        private string[] RegistryUrls() => _registryUrls().Select(url => {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new InvalidDataException("Invalid DLL registry URL.");
            return uri.AbsoluteUri.TrimEnd('/');
        }).Distinct(StringComparer.Ordinal).OrderBy(url => url, StringComparer.Ordinal).ToArray();

        private string SourceSignature() => JsonSerializer.Serialize(RegistryUrls());

        private Task<IReadOnlyList<DllRelease>> ReadRegistryAsync(string databaseUrl) => ReadRegistryAsync(_http, databaseUrl);

        public static async Task<IReadOnlyList<DllRelease>> ReadRegistryAsync(HttpClient http, string databaseUrl,
            CancellationToken cancellationToken = default) {
            // The package list is authoritative. A stale legacy index must not
            // re-approve removed releases or block metadata/target updates.
            using var listResponse = await http.GetAsync(databaseUrl + "/plugin_list_index.txt", cancellationToken);
            if (listResponse.StatusCode == HttpStatusCode.NotFound) {
                using var legacyResponse = await http.GetAsync(databaseUrl + "/index.json", cancellationToken);
                // Mod-only registries have neither format.
                return legacyResponse.StatusCode == HttpStatusCode.NotFound ? [] : ParseIndex(await ReadResponse(legacyResponse));
            }
            var packages = (await ReadResponse(listResponse)).Split('\n').Select(line => line.Trim()).Where(line => line.Length != 0);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var merged = new Dictionary<string, DllRelease>(StringComparer.OrdinalIgnoreCase);
            foreach (var package in packages) {
                if (!Regex.IsMatch(package, "^[A-Za-z0-9_-]+/[A-Za-z0-9_-]+$") || !seen.Add(package))
                    throw new InvalidDataException("Invalid or duplicate plugin package identifier.");
                using var packageResponse = await http.GetAsync($"{databaseUrl}/packages/{package}.json", cancellationToken);
                foreach (var release in ParsePackage(await ReadResponse(packageResponse), package))
                    merged.Add(release.Key, release);
            }
            return merged.Values.ToArray();
        }

        public static IReadOnlyList<DllRelease> ParsePackage(string json, string identifier) {
            if (!Regex.IsMatch(identifier, "^[A-Za-z0-9_-]+/[A-Za-z0-9_-]+$"))
                throw new InvalidDataException("Invalid plugin package identifier.");
            var parts = identifier.Split('/');
            var data = JsonSerializer.Deserialize<PluginPackage>(json) ?? throw new InvalidDataException("Missing plugin metadata.");
            if (data.LatestReleaseInfo == null || data.Releases == null || data.Releases.Count == 0)
                throw new InvalidDataException("Incomplete plugin metadata.");
            data.LatestReleaseInfo.Validate();
            if (data.LatestReleaseInfo.RepoUrl != null && !data.LatestReleaseInfo.RepoUrl.Equals($"https://github.com/{identifier}", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Plugin repository mismatch.");
            var latest = data.Releases.OrderByDescending(release => release?.ReleaseDate).FirstOrDefault(release => release?.Info != null)?.Info;
            if (latest == null || CanonicalInfo(latest) != CanonicalInfo(data.LatestReleaseInfo))
                throw new InvalidDataException("Plugin latest-release metadata mismatch.");
            // Upstream permits null info/date/filename for previously approved
            // historical releases inside an otherwise metadata-backed package.
            return ValidateReleases(data.Releases.Select(record => {
                if (record == null) throw new InvalidDataException("Null plugin release.");
                return record.ToDllRelease(parts[0], parts[1]);
            }).ToArray());
        }

        private static async Task<string> ReadResponse(HttpResponseMessage response) {
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Insecure DLL metadata redirect.");
            return await response.Content.ReadAsStringAsync();
        }

        internal static string Canonical(DllRelease release) => JsonSerializer.Serialize(release with {
            Organization = release.Organization.ToLowerInvariant(),
            Name = release.Name.ToLowerInvariant(),
            Tag = release.Tag ?? release.Version,
            Info = release.Info == null ? null : NormalizeInfo(release.Info)
        });

        private static PluginInfo NormalizeInfo(PluginInfo info) => info with {
            PluginDependencies = info.RequiredPlugins,
            ModDependencies = info.RequiredMods,
            Dependencies = null,
            ImageUrls = info.ImageUrls ?? [],
            Schema = null
        };

        private static string CanonicalInfo(PluginInfo info) => JsonSerializer.Serialize(NormalizeInfo(info));

        private void EnableDefault() {
            if (!_defaultPending) return;
            var latest = Releases.Where(r => r.Id == DefaultPluginId)
                .Where(r => !SemVersion.Parse(r.Version, SemVersionStyles.Strict).IsPrerelease)
                .OrderByDescending(r => SemVersion.Parse(r.Version, SemVersionStyles.Strict),
                    SemVersion.PrecedenceComparer).FirstOrDefault();
            if (latest == null) return;
            _enabled[latest.Id] = latest.Version;
            Save();
            _defaultPending = false;
        }

        public bool IsEnabled(DllRelease release) {
            lock (_gate) return _enabled.TryGetValue(release.Id, out var version) && version == release.Version;
        }

        public IReadOnlyDictionary<string, string> EnabledSelections {
            get { lock (_gate) return new Dictionary<string, string>(_enabled, StringComparer.OrdinalIgnoreCase); }
        }

        public IReadOnlyList<DllRelease> GetEnabledReleases(bool server = false) {
            lock (_gate) return EnabledForTarget(server);
        }

        // Revoking a selection never requires registry approval and never touches DLL files.
        public void Disable(string id) {
            lock (_gate) {
                if (!_enabled.Remove(id, out var previous)) return;
                try { Save(); }
                catch { _enabled[id] = previous; throw; }
            }
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SetEnabled(DllRelease release, bool enabled) {
            if (!enabled) {
                if (IsEnabled(release)) Disable(release.Id);
                return;
            }
            lock (_gate) {
                EnsureCurrentSources();
                // Refresh reparses metadata collections, so record equality alone rejects
                // unchanged releases held by existing cards. Approval still requires the
                // complete current registry record, not just the same id/version.
                var registered = Releases.SingleOrDefault(candidate => candidate.Key.Equals(release.Key, StringComparison.OrdinalIgnoreCase));
                if (registered == null || Canonical(registered) != Canonical(release))
                    throw new InvalidOperationException("Unregistered DLL. Refresh Plugin List and select a current release.");
                release = registered;
                var previous = _enabled.GetValueOrDefault(release.Id);
                _enabled[release.Id] = release.Version;
                try { Save(); }
                catch {
                    if (previous == null) _enabled.Remove(release.Id);
                    else _enabled[release.Id] = previous;
                    throw;
                }
            }
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        private void Save() {
            if (_statePath != null) WriteAtomic(_statePath, JsonSerializer.Serialize(_enabled));
        }

        private static void WriteAtomic(string path, string contents) {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(temp, contents);
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public void ValidatePakPlan(PakLaunchPlan plan, bool server = false) {
            lock (_gate) DependencyValidator.Validate(plan.Releases, EnabledForTarget(server));
        }

        private DllRelease[] SelectedReleases(bool server = false) {
            lock (_gate) {
                var selected = EnabledForTarget(server);
                DependencyValidator.Validate(_modReleases(server), selected);
                var ordered = new List<DllRelease>();
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void Visit(DllRelease release) {
                    if (visited.Contains(release.Id)) return;
                    if (!visiting.Add(release.Id)) throw new InvalidOperationException("Circular plugin dependency.");
                    foreach (var dependency in release.Info?.RequiredPlugins ?? []) {
                        var url = new Uri(dependency.RepoUrl);
                        var id = url.AbsolutePath.Trim('/');
                        var required = selected.SingleOrDefault(candidate => candidate.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                        if (required == null || !PluginInfo.MatchesVersion(required.Version, dependency.Version))
                            throw new InvalidOperationException($"Enable a compatible registered dependency first: {id} {dependency.Version}");
                        Visit(required);
                    }
                    visiting.Remove(release.Id);
                    visited.Add(release.Id);
                    ordered.Add(release);
                }
                foreach (var release in selected) Visit(release);
                return ordered.ToArray();
            }
        }

        private static bool AppliesToTarget(DllRelease release, bool server) =>
            release.Info?.Target is null or "shared" || release.Info.Target == (server ? "server" : "client");

        private DllRelease[] EnabledForTarget(bool? server) {
            EnsureCurrentSources();
            if (_defaultPending) throw new InvalidOperationException("The default plugin is not registered. Refresh the DLL index before launching.");
            return _enabled.Select(pair => Releases.SingleOrDefault(r => r.Id.Equals(pair.Key, StringComparison.OrdinalIgnoreCase) && r.Version == pair.Value)
                ?? throw new InvalidOperationException($"Enabled DLL is no longer registered: {pair.Key}:{pair.Value}"))
                .Where(release => server == null || AppliesToTarget(release, server.Value)).ToArray();
        }

        public IReadOnlyList<(DllRelease Current, DllRelease Latest)> GetUpdateCandidates(bool? server, bool allowUnstable) {
            lock (_gate) {
                var updates = new List<(DllRelease, DllRelease)>();
                foreach (var current in EnabledForTarget(server)) {
                    var latest = Releases.Where(release => release.Id.Equals(current.Id, StringComparison.OrdinalIgnoreCase)
                            && (server == null || AppliesToTarget(release, server.Value))
                            && (allowUnstable || !SemVersion.Parse(release.Version, SemVersionStyles.Strict).IsPrerelease))
                        .OrderByDescending(release => SemVersion.Parse(release.Version, SemVersionStyles.Strict),
                            SemVersion.PrecedenceComparer).FirstOrDefault();
                    if (latest != null && SemVersion.Parse(latest.Version, SemVersionStyles.Strict)
                        .ComparePrecedenceTo(SemVersion.Parse(current.Version, SemVersionStyles.Strict)) > 0)
                        updates.Add((current, latest));
                }
                return updates;
            }
        }

        private void EnsureCurrentSources() {
            if (_approvedSources != SourceSignature())
                throw new InvalidOperationException("DLL registry settings changed. Refresh Plugin Manager before launching.");
        }

        // Linux injects immutable, content-addressed cache objects. Never unlink an
        // installed pathname: Unix cannot bind that deletion to a validated handle.
        private string GetPath(DllRelease release) => OperatingSystem.IsLinux() ? GetCachePath(release) : GetInstalledPath(release);
        private string GetInstalledPath(DllRelease release) => Path.Combine(_root, release.Organization, release.Name, release.EffectiveFileName);
        private string GetLegacyPath(DllRelease release) => Path.Combine(_root, release.Organization, release.Name, release.Sha256, release.EffectiveFileName);
        private string GetLegacyCliPath(DllRelease release) => Path.Combine(_legacyCliRoot, release.Sha256, release.EffectiveFileName);
        private string GetCachePath(DllRelease release) => Path.Combine(_cacheRoot, release.Sha256, release.EffectiveFileName);

        private static bool MatchesFile(string path, DllRelease release) {
            using var stream = File.OpenRead(path);
            try { ValidateBytes(stream, release); return true; }
            catch (InvalidDataException) { return false; }
        }

        // Availability is a hint, not approval to inject; preparation and injection revalidate.
        public bool IsAvailableLocally(DllRelease release) {
            release.Validate();
            return new[] { GetPath(release), GetInstalledPath(release), GetLegacyPath(release), GetLegacyCliPath(release), GetCachePath(release) }
                .Distinct(StringComparer.Ordinal).Any(path => {
                    try { return MatchesFile(path, release); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
                });
        }

        private DllRelease? ManagedReleaseAt(string path) => Releases.FirstOrDefault(release =>
            (GetPath(release).Equals(path, StringComparison.OrdinalIgnoreCase)
             || GetLegacyPath(release).Equals(path, StringComparison.OrdinalIgnoreCase)
             || GetLegacyCliPath(release).Equals(path, StringComparison.OrdinalIgnoreCase))
            && MatchesFile(path, release));

        public static void ValidateBytes(Stream stream, DllRelease release) {
            release.Validate();
            stream.Position = 0;
            if (stream.Length != release.Size ||
                !Convert.ToHexString(SHA256.HashData(stream)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidDataException($"DLL size or SHA-256 mismatch: {release.Key}");
            }
            stream.Position = 0;
        }

        public Task PrepareAsync(bool server = false, bool allowDownloads = true, CancellationToken cancellationToken = default,
            Func<DllRelease, bool>? allowDownload = null) =>
            PrepareAsync(server, allowDownloads, null, cancellationToken, allowDownload);

        private async Task PrepareAsync(bool server, bool allowDownloads, Action<string>? activePublishing,
            CancellationToken cancellationToken = default, Func<DllRelease, bool>? allowDownload = null) {
            var selected = SelectedReleases(server);
            // Fill and validate the cache before changing any installed DLLs.
            foreach (var release in selected) {
                cancellationToken.ThrowIfCancellationRequested();
                var path = GetPath(release);
                if (File.Exists(path) && !MatchesFile(path, release) && ManagedReleaseAt(path) == null)
                    throw new InvalidDataException($"Unrecognized DLL at managed path; file left unchanged: {path}");
                var cache = GetCachePath(release);
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                using var cacheLease = await AssetCacheFiles.LockAsync(Path.Combine(Path.GetDirectoryName(cache)!, ".lock"), cancellationToken);
                if (File.Exists(cache)) {
                    using var existing = File.OpenRead(cache);
                    ValidateBytes(existing, release);
                    continue;
                }
                var installed = new[] { path, GetInstalledPath(release), GetLegacyPath(release), GetLegacyCliPath(release) }
                    .FirstOrDefault(candidate => File.Exists(candidate) && MatchesFile(candidate, release));
                if (installed != null) {
                    CopyValidated(installed, cache, release);
                    continue;
                }
                if (!allowDownloads || allowDownload?.Invoke(release) == false)
                    throw new InvalidOperationException($"Automatic plugin downloads are disabled; missing registered DLL: {release.Key}");
                var temp = cache + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try {
                    using var response = await _http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                    response.EnsureSuccessStatusCode();
                    if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                        throw new InvalidDataException("Insecure DLL download redirect.");
                    await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
                    await using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) {
                        var buffer = new byte[81920];
                        long total = 0;
                        int count;
                        while ((count = await source.ReadAsync(buffer, cancellationToken)) != 0) {
                            total += count;
                            if (total > release.Size) throw new InvalidDataException("DLL exceeds registered size.");
                            await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                        }
                        await target.FlushAsync(cancellationToken);
                        target.Position = 0;
                        ValidateBytes(target, release);
                    }
                    try { File.Move(temp, cache); }
                    catch (IOException) when (File.Exists(cache)) {
                        using var winner = File.OpenRead(cache);
                        ValidateBytes(winner, release);
                    }
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            lock (_gate) {
                cancellationToken.ThrowIfCancellationRequested();
                if (!SelectedReleases(server).SequenceEqual(selected))
                    throw new InvalidOperationException("Plugin selections or metadata changed during preparation. Launch again.");
                var active = selected.Select(GetPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // Only validated files at paths owned by this manager may be archived.
                // Unknown names/versions, even inside Managed, are left untouched.
                foreach (var managedRoot in new[] { _root, _legacyCliRoot }.Where(root => !OperatingSystem.IsLinux() && Directory.Exists(root))) {
                    foreach (var path in Directory.EnumerateFiles(managedRoot, "*", SearchOption.AllDirectories).ToArray()) {
                        var release = ManagedReleaseAt(path);
                        if (release == null || (active.Contains(path) && selected.Any(candidate =>
                            GetPath(candidate).Equals(path, StringComparison.OrdinalIgnoreCase) && MatchesFile(path, candidate))))
                            continue;
                        CopyValidated(path, GetCachePath(release), release, archive: true);
                    }
                }
                foreach (var release in selected) {
                    var path = GetPath(release);
                    if (!File.Exists(path)) CopyValidated(GetCachePath(release), path, release,
                        beforePublish: activePublishing == null ? null : () => activePublishing(path), overwrite: false);
                    using var installed = File.OpenRead(path);
                    ValidateBytes(installed, release);
                }
            }
        }

        private static void CopyValidated(string source, string destination, DllRelease release,
            bool archive = false, Action? cachePublished = null, Action? beforePublish = null, bool overwrite = true) {
            // Unix pathname unlink cannot condition deletion on an open file identity.
            // Keep portable validation/copying, but never silently use unsafe archival.
            if (archive && !OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("Safe managed DLL archival requires Windows file handles.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                using var input = archive ? OpenForArchive(source)
                    : new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                ValidateBytes(input, release);
                if (!archive && !overwrite) {
                    // The validated cache handle denies replacement on Windows until
                    // publication completes. Never overwrite shared DLL bytes in place.
                    beforePublish?.Invoke();
                    if (AssetCacheFiles.TryCreateHardLink(destination, source)) return;
                }
                // A linked source and its cache object have the same identity. Do not
                // replace that cache entry while the archival handle protects it.
                using var existingCache = archive && File.Exists(destination)
                    ? new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)
                    : null;
                if (existingCache != null) ValidateBytes(existingCache, release);
                else {
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) {
                        input.CopyTo(output);
                        ValidateBytes(output, release);
                    }
                    if (archive || overwrite) beforePublish?.Invoke();
                    // Active publication must fail if another writer won the name.
                    File.Move(temp, destination, overwrite);
                }
                // Deterministic test boundary: the cache exists, and the validated
                // source must still deny writes, renames and pathname replacement.
                cachePublished?.Invoke();
                if (archive) {
                    byte delete = 1; // FILE_DISPOSITION_INFO.DeleteFile (BOOLEAN)
                    if (!SetFileInformationByHandle(input.SafeFileHandle, 4, ref delete, 1))
                        throw new IOException("Could not delete the validated managed DLL.", new Win32Exception(Marshal.GetLastWin32Error()));
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private static FileStream OpenForArchive(string path) {
            // GENERIC_READ | DELETE, FILE_SHARE_READ, OPEN_EXISTING. Do not grant
            // FILE_SHARE_WRITE/DELETE: the validated identity stays protected until
            // deletion is marked on this very handle and the handle closes.
            var handle = CreateFileW(path, 0x80010000, 1, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid) {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new IOException("Could not protect the managed DLL for archival.", new Win32Exception(error));
            }
            try { return new FileStream(handle, FileAccess.Read); }
            catch { handle.Dispose(); throw; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
            ref byte information, uint size);

        // Read handles deny writes/deletion on Windows until injection completes.
        public IReadOnlyList<ValidatedDll> OpenForInjection(bool server = false) {
            var files = new List<ValidatedDll>();
            try {
                foreach (var release in SelectedReleases(server)) {
                    var path = GetPath(release);
                    var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    try { ValidateBytes(stream, release); }
                    catch { stream.Dispose(); throw; }
                    files.Add(new ValidatedDll(path, stream, release.Size, release.Sha256));
                }
                return files;
            }
            catch {
                foreach (var file in files) file.Dispose();
                throw;
            }
        }
    }

    public sealed class ValidatedDll : IDisposable {
        public string Path { get; }
        public long Size { get; }
        public string Sha256 { get; }
        private readonly Stream _stream;
        internal ValidatedDll(string path, Stream stream, long size, string sha256) {
            Path = path; _stream = stream; Size = size; Sha256 = sha256;
        }
        public void Dispose() => _stream.Dispose();
    }
}