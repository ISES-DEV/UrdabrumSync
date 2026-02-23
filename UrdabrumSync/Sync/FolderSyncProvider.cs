using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace UrdabrumSync.Sync
{
    public class FolderSyncProvider : ISyncProvider
    {
        private readonly string rootPath;
        private readonly int retries;
        private readonly int retryDelayMs;

        public FolderSyncProvider(string rootPath, int retries = 6, int retryDelayMs = 250)
        {
            this.rootPath = rootPath ?? string.Empty;
            this.retries = retries;
            this.retryDelayMs = retryDelayMs;
        }

        public string ProviderId => "Folder";

        public SyncProviderHealth CheckHealth()
        {
            if (string.IsNullOrWhiteSpace(rootPath))
            {
                return SyncProviderHealth.Failed("Folder path is empty.");
            }

            try
            {
                Directory.CreateDirectory(rootPath);
                var probeFile = Path.Combine(rootPath, ".urd-healthcheck");
                using (var fs = new FileStream(probeFile, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    sw.Write("ok");
                }
                File.Delete(probeFile);
                return SyncProviderHealth.Ok();
            }
            catch (Exception ex)
            {
                return SyncProviderHealth.Failed("Folder provider health-check failed: " + ex.Message);
            }
        }

        public IReadOnlyList<RemoteFileInfo> ListFiles(string relativePath)
        {
            var fullPath = ResolveSafePath(relativePath);
            if (!Directory.Exists(fullPath))
            {
                return Array.Empty<RemoteFileInfo>();
            }

            return Directory
                .GetFiles(fullPath, "*", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .Select(file => new RemoteFileInfo
                {
                    RelativePath = GetRelativePathFromRoot(file.FullName),
                    SizeBytes = file.Length,
                    LastWriteUtc = file.LastWriteTimeUtc
                })
                .ToList();
        }

        public string ReadText(string relativePath)
        {
            var path = ResolveSafePath(relativePath);
            return WithRetry(() =>
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                {
                    return sr.ReadToEnd();
                }
            });
        }

        public void WriteTextAtomic(string relativePath, string content)
        {
            var targetPath = ResolveSafePath(relativePath);
            var parent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            var tempPath = targetPath + ".tmp";
            WithRetry(() =>
            {
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    sw.Write(content ?? string.Empty);
                }
                if (File.Exists(targetPath))
                {
                    File.Replace(tempPath, targetPath, null, true);
                }
                else
                {
                    File.Move(tempPath, targetPath);
                }
                return true;
            });
        }

        public void Delete(string relativePath)
        {
            var path = ResolveSafePath(relativePath);
            if (!File.Exists(path))
            {
                return;
            }

            WithRetry(() =>
            {
                File.Delete(path);
                return true;
            });
        }

        private T WithRetry<T>(Func<T> action)
        {
            Exception lastError = null;
            for (var i = 1; i <= retries; i++)
            {
                try
                {
                    return action();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    lastError = ex;
                    if (i == retries)
                    {
                        break;
                    }
                    Thread.Sleep(retryDelayMs);
                }
            }

            throw new IOException("Folder sync provider operation failed after retries.", lastError);
        }

        private string ResolveSafePath(string relativePath)
        {
            var normalized = (relativePath ?? string.Empty)
                .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);
            var fullRoot = Path.GetFullPath(rootPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullPath = Path.GetFullPath(Path.Combine(fullRoot, normalized));
            var fullRootWithSeparator = fullRoot + Path.DirectorySeparatorChar;
            if (!fullPath.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) &&
                !fullPath.StartsWith(fullRootWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Relative path escapes sync root.");
            }

            return fullPath;
        }

        private string GetRelativePathFromRoot(string fullPath)
        {
            var fullRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var value = fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)
                ? fullPath.Substring(fullRoot.Length)
                : fullPath;
            return value.Replace(Path.DirectorySeparatorChar, '/');
        }
    }
}
