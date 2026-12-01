using LanguageExt;
using LanguageExt.Common;
using LanguageExt.UnsafeValueAccess;
using System.Collections.Immutable;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Utilities;
using static LanguageExt.Prelude;

namespace UnchainedLauncher.Core.Services.Mods.Registry {
    public class LocalModRegistry : JsonRegistry {
        public override string Name => $"Local filesystem registry at {RegistryPath}";

        private string _registryPathInternal;

        public string RegistryPath {
            get => _registryPathInternal;
            set { _registryPathInternal = !Path.IsPathRooted(value) ? Path.GetFullPath(value) : value; }
        }

        public LocalModRegistry(string registryPath) {
            if (registryPath == "")
                registryPath = "LocalModRegistry";

            _registryPathInternal = ""; // Technically does nothing, but cleans up a warning.
            RegistryPath = registryPath;

            if (!Directory.Exists(RegistryPath)) Directory.CreateDirectory(RegistryPath);
        }

        public event Action<ReleaseCoordinates>? OnRegistryChanged;

        public override EitherAsync<ModPakStreamAcquisitionFailure, FileWriter> DownloadPak(ReleaseCoordinates coordinates, string outputLocation) {
            return GetMod(coordinates)
                .Map(releaseMetadata => Optional(releaseMetadata.Releases.Find(x => x.Tag == coordinates.Version)))
                .MapLeft(e => new ModPakStreamAcquisitionFailure(coordinates, e))
                .Bind(maybeRelease => maybeRelease.ToEitherAsync(() =>
                    new ModPakStreamAcquisitionFailure(
                        coordinates,
                        Error.New($"Failed to fetch pak. No releases found for {coordinates.Org} / {coordinates.ModuleName} / {coordinates.Version}.")
                )))
                .Bind(ModPakStream)
                .Map(sizedStream => new FileWriter(outputLocation, sizedStream.Stream, sizedStream.Size));
        }

        public async Task<bool> DeleteRelease(ReleaseCoordinates coordinates) {
            return await GetMod(coordinates)
                .Bind(mod => GetModRelease(coordinates)
                .Map(release => (mod, release)))
                .Match(
                    result => {
                        var mod = result.mod!;
                        var toDelete = result.release!;

                        var modPath = Path.Combine(RegistryPath, coordinates.Org, coordinates.ModuleName);
                        var releasePath = Path.Combine(modPath, toDelete.Tag);
                        mod.Releases.Remove(toDelete);

                        if (mod.Releases.Count == 0) {
                            Directory.Delete(modPath, true);
                        }
                        else {
                            Directory.Delete(releasePath, true);
                            WriteMod(mod with {
                                // we know this unwrap is safe because if there were no releases, we would have deleted
                                LatestReleaseInfo = mod.LatestRelease.ValueUnsafe().Info
                            });
                        }

                        OnRegistryChanged?.Invoke(coordinates);
                        return true;
                    },
                    _ => {
                        Logger.Warn($"Failed to delete release {coordinates.Org}/{coordinates.ModuleName}/{coordinates.Version}. Mod or specific release not found.");
                        return false;
                    }
                );
        }

        public async Task AddRelease(Release newVersion, string pakPath) {
            ReleaseCoordinates coordinates = ReleaseCoordinates.FromRelease(newVersion);
            string modDirectory = Path.Combine(RegistryPath, coordinates.Org, coordinates.ModuleName);
            string modJsonPath = Path.Combine(modDirectory, $"{coordinates.ModuleName}.json");
            var mod = await InternalGetModMetadata(modJsonPath)
                .Match(
                    existing => new Mod(
                                newVersion.Info,
                                existing.Releases
                                    .Filter(x => !ReleaseCoordinates.FromRelease(x).Matches(newVersion))
                                    .Append(newVersion).ToList()
                            ),
                    _ => new Mod(
                        newVersion.Info,
                        new List<Release> { newVersion }
                        )
                    );

            await CopyFileForRelease(newVersion, pakPath);
            WriteMod(mod);
            OnRegistryChanged?.Invoke(coordinates);
        }

        private Task CopyFileForRelease(Release release, string sourceFile) {
            return Task.Run(() => {
                string releaseDirectory = Path.Combine(
                    RegistryPath,
                    release.Info.Organization,
                    release.Info.Name,
                    release.Tag
                );

                string releasePakPath = Path.Combine(releaseDirectory, release.PakFileName);
                Directory.CreateDirectory(releaseDirectory);
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (Path.GetFullPath(sourceFile).Equals(Path.GetFullPath(releasePakPath), comparison)) return;
                var temporary = releasePakPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try {
                    File.Copy(sourceFile, temporary, overwrite: false);
                    using (var stream = new FileStream(temporary, FileMode.Open, FileAccess.Write, FileShare.None))
                        stream.Flush(flushToDisk: true);
                    File.Move(temporary, releasePakPath, overwrite: true);
                }
                finally { File.Delete(temporary); }
            });
        }

        private void WriteMod(Mod modToWrite) {
            ModIdentifier ident = ModIdentifier.FromMod(modToWrite);
            string modDirectory = Path.Combine(RegistryPath, ident.Org, ident.ModuleName);
            string manifestPath = Path.Combine(modDirectory, $"{ident.ModuleName}.json");
            AtomicFile.WriteAllText(manifestPath, JsonHelpers.Serialize(modToWrite));
        }

        private EitherAsync<RegistryMetadataException, Mod> InternalGetModMetadata(string jsonManifestPath) {
            var dir = Path.GetDirectoryName(jsonManifestPath);
            if (dir == null) {
                return
                    LeftAsync<RegistryMetadataException, Mod>(RegistryMetadataException.Parse($"Failed to parse json manifest path {jsonManifestPath}. Got null directory name.", None));
            }

            var parts = dir.Split(Path.DirectorySeparatorChar);
            if (parts.Length() < 2) return LeftAsync<RegistryMetadataException, Mod>(RegistryMetadataException.PackageListRetrieval($"Failed to determine module id for file at path {jsonManifestPath}", None));
            var modIdParts = parts.Reverse().Take(2).Reverse();

            return GetMod(new ModIdentifier(modIdParts.First(), modIdParts.Last()));
        }

        public override Task<GetAllModsResult> GetAllMods() {
            return Task
                .Run(() => Directory.EnumerateFiles(RegistryPath, "*.json", SearchOption.AllDirectories)
                    .Where(path => !Path.GetRelativePath(RegistryPath, path).StartsWith("dll_db" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                .Bind(paths =>
                    paths.ToImmutableList()
                        .Select(InternalGetModMetadata)
                        .Partition()
                        .Select(t => new GetAllModsResult(t.Lefts, t.Rights))
                );
        }

        protected override EitherAsync<RegistryMetadataException, string> GetModMetadataString(ModIdentifier modId) {
            return EitherAsync<RegistryMetadataException, string>
                .Right(Path.Combine(RegistryPath, modId.Org, modId.ModuleName))
                .BindAsync(path => Task.Run(() => {
                    if (!Directory.Exists(path))
                        return EitherAsync<RegistryMetadataException, string>
                            .Left(RegistryMetadataException.NotFound(modId, Some(Error.New(new IOException("File not found")))));

                    var manifests = Directory.EnumerateFiles(path, "*.json", SearchOption.TopDirectoryOnly);

                    switch (manifests.Count()) {
                        case > 1:
                            Logger.Warn($"Found multiple candidates for manifests at {path}. Using the first one.");
                            break;
                        case 0:
                            return LeftAsync<RegistryMetadataException, string>(RegistryMetadataException.NotFound(modId, Some(Error.New("No manifests"))));
                    }

                    var manifest = manifests.Single();

                    return Prelude
                        .TryAsync(Task.Run(() => File.ReadAllText(manifest)))
                        .ToEither()
                        .MapLeft(e => RegistryMetadataException.NotFound(modId, e));
                }));
        }

        private EitherAsync<ModPakStreamAcquisitionFailure, SizedStream> ModPakStream(Release release) {
            // Paks will be found in PakReleasesDir/org/repoName/releaseTag/fileName
            var path = GetPakPath(release);

            if (!File.Exists(path))
                return
                    LeftAsync<ModPakStreamAcquisitionFailure, SizedStream>(
                            new ModPakStreamAcquisitionFailure(
                                ReleaseCoordinates.FromRelease(release),
                                Error.New($"Failed to fetch pak. File not found: {path}")
                            )
                        );

            return
                TryAsync(Task.Run(() => File.OpenRead(path)))
                    .Map(stream => new SizedStream(stream, stream.Length))
                    .ToEither()
                    .MapLeft(e =>
                        new ModPakStreamAcquisitionFailure(
                            ReleaseCoordinates.FromRelease(release),
                            Error.New($"Failed to fetch pak from {path}.", e)
                        )
                    );
        }

        private string GetPakPath(Release release) => Path.Combine(RegistryPath, release.Info.Organization, release.Info.RepoName, release.Tag, release.PakFileName);

        public override Task<long?> GetPakSize(Release release, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            try { return Task.FromResult<long?>(new FileInfo(GetPakPath(release)).Length); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Task.FromResult<long?>(null); }
        }
    }
}