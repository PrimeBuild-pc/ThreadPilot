namespace ThreadPilot.Services
{
    using System;
    using System.IO;
    using System.Text;
    using System.Threading.Tasks;

    internal static class AtomicFileWriter
    {
        // User-selected exports may already have a neighbouring .bak file owned by the user.
        internal static async Task SaveExportAsync(string path, Stream content)
        {
            var staging = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
            var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            try
            {
                using (file) await content.CopyToAsync(file);
                await RetryAsync(() => File.Move(staging, path, overwrite: true));
            }
            finally { File.Delete(staging); }
        }

        public static async Task WriteAllTextAsync(string filePath, string content, Encoding? encoding = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("File path cannot be null or empty.", nameof(filePath));
            }

            var targetDirectory = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(targetDirectory))
            {
                throw new InvalidOperationException($"Cannot determine target directory for path '{filePath}'.");
            }

            Directory.CreateDirectory(targetDirectory);

            var tempFilePath = Path.Combine(targetDirectory, $".{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");
            var backupFilePath = filePath + ".bak";

            try
            {
                encoding ??= new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                await using (var temp = new FileStream(tempFilePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
                {
                    await temp.WriteAsync(encoding.GetBytes(content));
                    temp.Flush(true); // reach disk before Replace so a power loss cannot leave an empty file
                }

                // Looked up again on every attempt: a failed Replace can leave the target moved aside.
                await RetryAsync(() =>
                {
                    if (File.Exists(filePath))
                    {
                        File.Replace(tempFilePath, filePath, backupFilePath, ignoreMetadataErrors: true);
                    }
                    else
                    {
                        File.Move(tempFilePath, filePath);
                    }
                });

                if (File.Exists(backupFilePath))
                {
                    try
                    {
                        await DeleteAsync(backupFilePath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // The new content is already in place; the next Replace overwrites this backup.
                    }
                }
            }
            finally
            {
                if (File.Exists(tempFilePath))
                {
                    File.Delete(tempFilePath);
                }
            }
        }

        internal static async Task<string> ReadAllTextAsync(string path)
        {
            var content = string.Empty;
            await RetryAsync(() => content = File.ReadAllText(path)).ConfigureAwait(false);
            return content;
        }

        internal static Task DeleteAsync(string path) => RetryAsync(() => File.Delete(path));

        // Antivirus and indexers open a file just written and deny deletion for a moment,
        // which fails Replace, Move, Delete and sometimes a read. Waits about 0.6 s in total, then gives up.
        private static async Task RetryAsync(Action operation)
        {
            for (var delay = 10; ; delay *= 2)
            {
                try
                {
                    operation();
                    return;
                }
                catch (Exception ex) when (delay <= 320 && ex is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(delay).ConfigureAwait(false);
                }
            }
        }
    }
}
