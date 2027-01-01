/*
 * ThreadPilot - JSON-backed persistent process rule store.
 */
namespace ThreadPilot.Services
{
    using System.IO;
    using System.Text.Json;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;

    public sealed class PersistentProcessRuleJsonStore : IPersistentProcessRuleStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
        };

        private readonly Func<string> filePathProvider;
        private readonly Action<string, string> copyFile;
        private readonly ILogger<PersistentProcessRuleJsonStore>? logger;
        private readonly SemaphoreSlim cacheLock = new(1, 1);
        private volatile IReadOnlyList<PersistentProcessRule>? cachedRules;
        private bool loadFailed;
        private bool preservationRequired;
        private DateTime? preservedVersion;

        public PersistentProcessRuleJsonStore(ILogger<PersistentProcessRuleJsonStore>? logger = null)
            : this(() => StoragePaths.PersistentRulesFilePath, logger)
        {
        }

        internal PersistentProcessRuleJsonStore(
            Func<string> filePathProvider,
            ILogger<PersistentProcessRuleJsonStore>? logger = null,
            Action<string, string>? copyFile = null)
        {
            this.filePathProvider = filePathProvider ?? throw new ArgumentNullException(nameof(filePathProvider));
            this.logger = logger;
            this.copyFile = copyFile ?? ((source, destination) => File.Copy(source, destination, overwrite: false));
        }

        public event EventHandler? Changed;

        public Task<IReadOnlyList<PersistentProcessRule>> LoadAsync() => this.LoadAsync(failOnUnreadable: false);

        Task<IReadOnlyList<PersistentProcessRule>> IPersistentProcessRuleStore.LoadForEditAsync() =>
            this.LoadAsync(failOnUnreadable: true);

        private async Task<IReadOnlyList<PersistentProcessRule>> LoadAsync(bool failOnUnreadable)
        {
            if (this.cachedRules != null)
            {
                return this.cachedRules;
            }

            await this.cacheLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (this.cachedRules != null)
                {
                    return this.cachedRules;
                }

                var filePath = this.filePathProvider();
                this.logger?.LogDebug("Loading persistent process rules from {FilePath}", filePath);
                try
                {
                    var json = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
                    var rules = JsonSerializer.Deserialize<List<PersistentProcessRule>>(json, JsonOptions) ?? [];
                    this.logger?.LogDebug("Loaded {RuleCount} persistent process rules from {FilePath}", rules.Count, filePath);
                    this.loadFailed = false;
                    this.preservationRequired = false;
                    return this.cachedRules = rules.ToArray();
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    this.logger?.LogDebug("Persistent process rules file does not exist at {FilePath}", filePath);
                    this.loadFailed = false;
                    this.preservationRequired = false;
                    return this.cachedRules = [];
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    this.loadFailed = true;

                    // The file is read again on every access: one copy of each version is enough.
                    var version = File.GetLastWriteTimeUtc(filePath);
                    this.preservationRequired = version != this.preservedVersion && !this.TryPreserveUnreadableFile(filePath, ex);
                    if (!this.preservationRequired)
                    {
                        this.preservedVersion = version;
                    }

                    this.logger?.LogWarning(ex, "Could not load persistent process rules from {FilePath}. The rule set will be re-read on the next access.", filePath);
                    if (failOnUnreadable)
                    {
                        throw new IOException("The saved process rules could not be read. Retry after the file becomes available.", ex);
                    }

                    return [];
                }
            }
            finally
            {
                this.cacheLock.Release();
            }
        }

        public async Task SaveAsync(IReadOnlyList<PersistentProcessRule> rules)
        {
            ArgumentNullException.ThrowIfNull(rules);

            await this.cacheLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var filePath = this.filePathProvider();
                this.logger?.LogDebug("Saving {RuleCount} persistent process rules to {FilePath}", rules.Count, filePath);
                if (this.preservationRequired && File.Exists(filePath))
                {
                    if (!this.TryPreserveUnreadableFile(filePath, null))
                    {
                        throw new IOException($"Cannot save persistent process rules because the existing file could not be preserved: {filePath}");
                    }

                    this.preservationRequired = false;
                }

                if (this.loadFailed)
                {
                    this.logger?.LogWarning(
                        "Saving {RuleCount} persistent process rules to {FilePath} after a failed read. A copy of the previous file was preserved next to it.",
                        rules.Count,
                        filePath);
                }

                try
                {
                    var json = JsonSerializer.Serialize(rules, JsonOptions);
                    await AtomicFileWriter.WriteAllTextAsync(filePath, json).ConfigureAwait(false);
                    this.cachedRules = rules.ToArray();
                    this.loadFailed = false;
                    this.logger?.LogDebug("Saved {RuleCount} persistent process rules to {FilePath}", rules.Count, filePath);
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    this.logger?.LogError(ex, "Could not save {RuleCount} persistent process rules to {FilePath}", rules.Count, filePath);
                    throw;
                }
            }
            finally
            {
                this.cacheLock.Release();
            }

            this.Changed?.Invoke(this, EventArgs.Empty);
        }

        private bool TryPreserveUnreadableFile(string filePath, Exception? readException)
        {
            var backupPath = $"{filePath}.unreadable.{DateTime.UtcNow:yyyyMMddHHmmssfff}.{Guid.NewGuid():N}";

            try
            {
                this.copyFile(filePath, backupPath);
                this.logger?.LogWarning(
                    readException,
                    "Preserved unreadable persistent process rules file as {BackupPath}",
                    backupPath);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                this.logger?.LogDebug(ex, "Could not preserve unreadable persistent process rules file {FilePath}", filePath);
                return false;
            }
        }
    }
}
