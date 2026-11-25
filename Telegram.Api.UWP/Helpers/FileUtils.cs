// 
// This is the source code of Telegram for Windows Phone v. 3.x.x.
// It is licensed under GNU GPL v. 2 or later.
// You should have received a copy of the license in this archive (see LICENSE).
// 
// Copyright Evgeny Nadymov, 2013-present.
// 
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Telegram.Api.Aggregator;
using Telegram.Api.Services.FileManager;
#if WIN_RT
using Windows.Storage;
#else
using Microsoft.Phone.Shell;
using System.IO.IsolatedStorage;
#endif
using Telegram.Api.TL;

namespace Telegram.Api.Helpers
{
    public static class FileUtils
    {
        private static string GetLocalPath(string fileName)
        {
            var baseDir = ApplicationData.Current.LocalFolder.Path;
            var cleaned = (fileName ?? string.Empty).TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(baseDir, cleaned);
        }

        private static string EnsureParentDirectory(string fullPath)
        {
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return fullPath;
        }

        public static async Task MergePartsToFileAsync(Func<DownloadablePart, string> getPartName, IEnumerable<DownloadablePart> parts, string fileName)
        {
            await Task.Run(() => MergePartsToFile(getPartName, parts, fileName)).ConfigureAwait(false);
        }

        public static void MergePartsToFile(Func<DownloadablePart, string> getPartName, IEnumerable<DownloadablePart> parts, string fileName)
        {
#if WINDOWS_PHONE
            using (var store = IsolatedStorageFile.GetUserStoreForApplication())
            {
                if (!store.FileExists(fileName))
                {
                    using (var stream = new IsolatedStorageFileStream(fileName, FileMode.OpenOrCreate, FileAccess.Write, store))
                    {
                        foreach (var part in parts)
                        {
                            var partFileName = getPartName(part);
                            using (var partStream = new IsolatedStorageFileStream(partFileName, FileMode.OpenOrCreate, FileAccess.Read, store))
                            {
                                var bytes = new byte[partStream.Length];
                                partStream.Read(bytes, 0, bytes.Length);
                                stream.Position = stream.Length;
                                stream.Write(bytes, 0, bytes.Length);
                            }

                            store.DeleteFile(partFileName);
                        }
                    }
                }
                else
                {
                    foreach (var part in parts)
                    {
                        var partFileName = getPartName(part);
                        if (store.FileExists(partFileName))
                        {
                            store.DeleteFile(partFileName);
                        }
                    }
                }
            }
#else
            var destPath = EnsureParentDirectory(GetLocalPath(fileName));
            if (!File.Exists(destPath))
            {
                using (var stream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    foreach (var part in parts)
                    {
                        var partFileName = getPartName(part);
                        var partPath = GetLocalPath(partFileName);
                        if (File.Exists(partPath))
                        {
                            using (var partStream = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                            {
                                partStream.CopyTo(stream);
                            }
                            try { File.Delete(partPath); } catch { }
                        }
                    }
                }
            }
            else
            {
                foreach (var part in parts)
                {
                    var partPath = GetLocalPath(getPartName(part));
                    if (File.Exists(partPath))
                    {
                        try { File.Delete(partPath); } catch { }
                    }
                }
            }
#endif
        }

        public static bool Delete(object syncRoot, string fileName)
        {
            try
            {
                lock (syncRoot)
                {
#if WIN_RT
                    var path = GetLocalPath(fileName);
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
#elif WINDOWS_PHONE
                    var storage = IsolatedStorageFile.GetUserStoreForApplication();

                    if (storage.FileExists(fileName))
                    {
                        storage.DeleteFile(fileName);
                    }
#endif
                }

                return true;
            }
            catch (Exception e)
            {
                TLUtils.WriteLine("FILE ERROR: cannot delete " + fileName, LogSeverity.Error);
                TLUtils.WriteException(e);
            }

            return false;
        }

        public static void Copy(object syncRoot, string fileName, string destinationFileName)
        {
            try
            {
                lock (syncRoot)
                {
#if WIN_RT
                    var src = GetLocalPath(fileName);
                    var dst = EnsureParentDirectory(GetLocalPath(destinationFileName));
                    if (File.Exists(src))
                    {
                        File.Copy(src, dst, true);
                    }
#elif WINDOWS_PHONE
                    var file = IsolatedStorageFile.GetUserStoreForApplication();

                    file.CopyFile(fileName, destinationFileName, true);
#endif
                }
            }
            catch (Exception e)
            {
                TLUtils.WriteLine("DB ERROR: cannot copy " + fileName, LogSeverity.Error);
                TLUtils.WriteException(e);
            }
        }

        public static void NotifyProgress(object itemsSyncRoot, IList<UploadableItem> items, UploadablePart part, ITelegramEventAggregator eventAggregator)
        {
            bool isComplete = false;
            bool isCanceled;
            var progress = 0.0;
            lock (itemsSyncRoot)
            {
                part.Status = PartStatus.Processed;
                isCanceled = part.ParentItem.Canceled;
                if (!isCanceled)
                {
                    isComplete = part.ParentItem.Parts.All(x => x.Status == PartStatus.Processed);
                    if (!isComplete)
                    {
                        double uploadedCount = part.ParentItem.Parts.Count(x => x.Status == PartStatus.Processed);
                        double totalCount = part.ParentItem.Parts.Count;
                        progress = uploadedCount / totalCount;
                    }
                    else
                    {
                        items.Remove(part.ParentItem);
                    }
                }
            }

            if (!isCanceled)
            {
                if (isComplete)
                {
                    SwitchIdleDetectionMode(true);
                    Execute.BeginOnThreadPool(() => eventAggregator.Publish(part.ParentItem));
                }
                else
                {
                    if (part.ParentItem.FileNotFound)
                    {
                        return;
                    }

                    var args = new UploadProgressChangedEventArgs(part.ParentItem, progress);
                    Execute.BeginOnThreadPool(() => eventAggregator.Publish(args));
                }
            }
        }

        public static void SwitchIdleDetectionMode(bool enabled)
        {
#if WINDOWS_PHONE
            var mode = enabled ? IdleDetectionMode.Enabled : IdleDetectionMode.Disabled;
            try
            {
                PhoneApplicationService.Current.UserIdleDetectionMode = mode;
            }
            catch (Exception ex)
            {
                Execute.ShowDebugMessage("UploadVideoFileManager UserIdleDetectionMode=" + mode + Environment.NewLine + ex);
            }
#endif
        }

        public static int GetChunkSize(long totalSize)
        {
            int chunkSize = 32 * 1024; // 32Kb
            if (totalSize > 256 * 1024 * Constants.MaximumChunksCount)
            {
                chunkSize = 512 * 1024;
            }
            else if (totalSize > 128 * 1024 * Constants.MaximumChunksCount)
            {
                chunkSize = 256 * 1024;
            }
            else if (totalSize > 64 * 1024 * Constants.MaximumChunksCount)
            {
                chunkSize = 128 * 1024;
            }
            else if (totalSize > 32 * 1024 * Constants.MaximumChunksCount)
            {
                chunkSize = 64 * 1024;
            }

            return chunkSize;
        }

        public static int GetPartsCount(long totalSize, int chunkSize)
        {
            return (int)(totalSize / chunkSize + (totalSize % chunkSize > 0 ? 1 : 0));
        }

        public static int GetLocalFileLength(string fileName)
        {
#if WINDOWS_PHONE
            using (var store = IsolatedStorageFile.GetUserStoreForApplication())
            {
                if (store.FileExists(fileName))
                {
                    using (var file = store.OpenFile(fileName, FileMode.Open, FileAccess.Read))
                    {
                        return (int)file.Length;
                    }
                }
            }

            return -1;
#else
            var path = GetLocalPath(fileName);
            if (File.Exists(path))
            {
                return (int)new FileInfo(path).Length;
            }

            return -1;
#endif
        }

        public static StorageFile GetLocalFile(string fileName)
        {
            try
            {
                return Task.Run(async () => await ApplicationData.Current.LocalFolder.GetFileAsync(fileName).AsTask().ConfigureAwait(false)).GetAwaiter().GetResult();
            }
            catch
            {
                return null;
            }
        }

        public static void CheckMissingPart(object syncRoot, DownloadablePart part, string partName)
        {
#if WINDOWS_PHONE
            if (part.Offset.Value == 0)
            {
                using (var store = IsolatedStorageFile.GetUserStoreForApplication())
                {
                    if (store.FileExists(partName))
                    {
                        store.DeleteFile(partName);
                    }
                }
            }

            using (var store = IsolatedStorageFile.GetUserStoreForApplication())
            {
                if (store.FileExists(partName))
                {
                    store.DeleteFile(partName);
                }

                using (var stream = new IsolatedStorageFileStream(partName, FileMode.OpenOrCreate, FileAccess.Write, store))
                {
                    var data = part.File.Bytes.Data;
                    part.File.Bytes = new TLString();
                    stream.Position = stream.Length;
                    stream.Write(data, 0, data.Length);

                    if (data.Length < part.Limit.Value && (part.Number + 1) != part.ParentItem.Parts.Count)
                    {
                        lock (syncRoot)
                        {
                            var complete = part.ParentItem.Parts.All(x => x.Status == PartStatus.Processed);
                            if (!complete)
                            {
                                var emptyBufferSize = part.Limit.Value - data.Length;
                                var position = stream.Position;

                                var missingPart = new DownloadablePart(part.ParentItem, new TLInt((int)position),
                                    new TLInt(emptyBufferSize), -part.Number);

                                var currentItemIndex = part.ParentItem.Parts.IndexOf(part);
                                part.ParentItem.Parts.Insert(currentItemIndex + 1, missingPart);
                            }
                        }
                    }
                }
            }
#else
            var partPath = EnsureParentDirectory(GetLocalPath(partName));
            if (File.Exists(partPath))
            {
                File.Delete(partPath);
            }

            using (var stream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var data = part.File.Bytes.Data;
                part.File.Bytes = new TLString();
                stream.Write(data, 0, data.Length);

                if (data.Length < part.Limit.Value && (part.Number + 1) != part.ParentItem.Parts.Count)
                {
                    lock (syncRoot)
                    {
                        var complete = part.ParentItem.Parts.All(x => x.Status == PartStatus.Processed);
                        if (!complete)
                        {
                            var emptyBufferSize = part.Limit.Value - data.Length;
                            var position = stream.Position;

                            var missingPart = new DownloadablePart(part.ParentItem, new TLInt((int)position),
                                new TLInt(emptyBufferSize), -part.Number);

                            var currentItemIndex = part.ParentItem.Parts.IndexOf(part);
                            part.ParentItem.Parts.Insert(currentItemIndex + 1, missingPart);
                        }
                    }
                }
            }
#endif
        }

        public static void WriteBytes(string fileName, byte[] bytes)
        {
#if WINDOWS_PHONE
            using (var store = IsolatedStorageFile.GetUserStoreForApplication())
            {
                using (var fileStream = store.OpenFile(fileName, FileMode.Create, FileAccess.Write))
                {
                    fileStream.Write(bytes, 0, bytes.Length);
                }
            }
#else
            var path = EnsureParentDirectory(GetLocalPath(fileName));
            File.WriteAllBytes(path, bytes ?? new byte[0]);
#endif
        }

        public static byte[] ReadBytes(string fileName, long position, long length)
        {
#if WINDOWS_PHONE
            byte[] bytes = null;
            using (var storage = IsolatedStorageFile.GetUserStoreForApplication())
            {
                using (var stream = storage.OpenFile(fileName, FileMode.Open, FileAccess.Read))
                {
                    stream.Position = position;
                    bytes = new byte[length];
                    stream.Read(bytes, 0, (int)length);
                }
            }

            return bytes;
#else
            var path = GetLocalPath(fileName);
            if (!File.Exists(path)) return null;

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                fs.Seek(position, SeekOrigin.Begin);
                var data = new byte[length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = fs.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                return data;
            }
#endif
        }

#if WP8
        public static async Task<Tuple<bool, byte[]>> FillBuffer(IStorageFile file, UploadablePart part)
        {
            try
            {
                if (part.ParentItem.FileNotFound)
                {
                    return new Tuple<bool, byte[]>(false, null);
                }

                System.Diagnostics.Debug.WriteLine("FillBuffer part=" + part.FilePart);
                using (var inStream = await file.OpenSequentialReadAsync().AsTask().ConfigureAwait(false))
                {
                    using (var stream = inStream.AsStreamForRead())
                    {
                        stream.Seek(part.Position, SeekOrigin.Begin);
                        var bytes = new byte[part.Count];

                        int offset = 0;
                        while (offset < bytes.Length)
                        {
                            int n = stream.Read(bytes, offset, bytes.Length - offset);
                            if (n <= 0) break;
                            offset += n;
                        }

                        if (part.ParentItem.Key != null
                            && part.ParentItem.IV != null)
                        {
                            var key = part.ParentItem.Key;
                            var iv = part.FilePart.Value == 0 ? part.ParentItem.IV : part.IV;

                            if (iv == null)
                            {
                                return new Tuple<bool, byte[]>(true, null);
                            }

                            byte[] nextIV;

                            var encryptedBytes = Utils.AesIge(bytes, key.Data, iv.Data, true, out nextIV);
                            bytes = encryptedBytes;

                            var nextPartId = part.FilePart.Value + 1;
                            if (part.ParentItem.Parts.Count > nextPartId)
                            {
                                part.ParentItem.Parts[nextPartId].IV = TLString.FromBigEndianData(nextIV);
                            }
                        }

                        return new Tuple<bool, byte[]>(true, bytes);
                    }
                }
            }
            catch (FileNotFoundException ex)
            {
                Logs.Log.Write(string.Format("FileUtils.FillBuffer bytes=null position={0} count={1} ex={2}", part.Position, part.Count, ex));
                Execute.ShowDebugMessage("FillBuffer FileNotFoundException\n" + ex);
                return new Tuple<bool, byte[]>(false, null);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("FillBuffer ex part=" + part.FilePart);
                Logs.Log.Write(string.Format("FileUtils.FillBuffer bytes=null position={0} count={1} ex={2}", part.Position, part.Count, ex));
                Execute.ShowDebugMessage("FillBuffer Exception\n" + ex);
                return new Tuple<bool, byte[]>(true, null);
            }
        }

        public static UploadableItem GetUploadableItem(TLLong fileId, TLObject owner, StorageFile file)
        {
            return GetUploadableItem(fileId, owner, file, null, null);
        }

        public static UploadableItem GetUploadableItem(TLLong fileId, TLObject owner, StorageFile file, TLString key, TLString iv)
        {
            var item = new UploadableItem(fileId, owner, file, key, iv);

            var props = Task.Run(async () => await file.GetBasicPropertiesAsync().AsTask().ConfigureAwait(false)).GetAwaiter().GetResult();
            var size = props.Size;
            item.Parts = GetItemParts(item, (int)size);
            return item;
        }

        private static List<UploadablePart> GetItemParts(UploadableItem item, int size)
        {
            var chunkSize = GetChunkSize(size);
            var partsCount = GetPartsCount(size, chunkSize);
            var parts = new List<UploadablePart>(partsCount);

            for (var i = 0; i < partsCount; i++)
            {
                var part = new UploadablePart(item, new TLInt(i), i * chunkSize, Math.Min(chunkSize, (long)size - i * chunkSize));
                parts.Add(part);
            }

            item.IsSmallFile = size < Constants.SmallFileMaxSize;

            return parts;
        }
#endif

        public static void Write(object syncRoot, string directoryName, string fileName, string str)
        {
#if WINDOWS_PHONE
            lock (syncRoot)
            {
                using (var store = IsolatedStorageFile.GetUserStoreForApplication())
                {
                    if (!store.DirectoryExists(directoryName))
                    {
                        store.CreateDirectory(directoryName);
                    }

                    using (var file = store.OpenFile(Path.Combine(directoryName, fileName), FileMode.Append))
                    {
                        var bytes = Encoding.UTF8.GetBytes(str);
                        file.Write(bytes, 0, bytes.Length);
                    }
                }
            }
#else
            lock (syncRoot)
            {
                try
                {
                    var dirPath = GetLocalPath(directoryName);
                    if (!Directory.Exists(dirPath))
                    {
                        Directory.CreateDirectory(dirPath);
                    }
                    var fullPath = Path.Combine(dirPath, fileName);
                    File.AppendAllText(fullPath, str ?? string.Empty, Encoding.UTF8);
                }
                catch { }
            }
#endif
        }

        public static void Clear(object syncRoot, string directoryName)
        {
#if WINDOWS_PHONE
            lock (syncRoot)
            {
                using (var store = IsolatedStorageFile.GetUserStoreForApplication())
                {
                    var fileNames = store.GetFileNames(Path.Combine(directoryName, "*.txt"));
                    foreach (var fileName in fileNames)
                    {
                        try
                        {
                            store.DeleteFile(Path.Combine(directoryName, fileName));
                        }
                        catch (Exception ex)
                        {
                            TLUtils.WriteException(ex);
                        }
                    }
                }
            }
#else
            lock (syncRoot)
            {
                try
                {
                    var dirPath = GetLocalPath(directoryName);
                    if (Directory.Exists(dirPath))
                    {
                        foreach (var file in Directory.GetFiles(dirPath))
                        {
                            try { File.Delete(file); } catch { }
                        }
                    }
                }
                catch { }
            }
#endif
        }

        public static void CopyLog(object syncRoot, string fromDirectoryName, string fromFileName, string toFileName, bool isEnabled)
        {
#if WINDOWS_PHONE
            lock (syncRoot)
            {
                using (var store = IsolatedStorageFile.GetUserStoreForApplication())
                {
                    if (store.FileExists(Path.Combine(fromDirectoryName, fromFileName)))
                    {
                        store.CopyFile(Path.Combine(fromDirectoryName, fromFileName), toFileName);
                    }
                    else
                    {
                        using (var file = store.OpenFile(toFileName, FileMode.Append))
                        {
                            var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                            var bytes = Encoding.UTF8.GetBytes(string.Format("{0} {1}{2}", timestamp, "Log.IsEnabled=" + isEnabled, Environment.NewLine));
                            file.Write(bytes, 0, bytes.Length);
                        }
                    }
                }
            }
#else
            lock (syncRoot)
            {
                try
                {
                    var srcPath = Path.Combine(GetLocalPath(fromDirectoryName), fromFileName);
                    var dstPath = EnsureParentDirectory(GetLocalPath(toFileName));
                    if (File.Exists(srcPath))
                    {
                        File.Copy(srcPath, dstPath, true);
                    }
                    else
                    {
                        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                        var line = string.Format("{0} {1}{2}", timestamp, "Log.IsEnabled=" + isEnabled, Environment.NewLine);
                        File.AppendAllText(dstPath, line, Encoding.UTF8);
                    }
                }
                catch { }
            }
#endif
        }

        public static Stream GetLocalFileStreamForRead(string fileName)
        {
#if WINDOWS_PHONE
            var store = IsolatedStorageFile.GetUserStoreForApplication();

            return new IsolatedStorageFileStream(fileName, FileMode.OpenOrCreate, store);
#else
            var path = EnsureParentDirectory(GetLocalPath(fileName));
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite);
#endif
        }

        public static Stream GetLocalFileStreamForWrite(string fileName)
        {
#if WINDOWS_PHONE
            var store = IsolatedStorageFile.GetUserStoreForApplication();

            return new IsolatedStorageFileStream(fileName, FileMode.Create, store);
#else
            var path = EnsureParentDirectory(GetLocalPath(fileName));
            return new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
#endif
        }

        public static void SaveWithTempFile<T>(string fileName, T data) where T : TLObject
        {
#if WINDOWS_PHONE
            using (var store = IsolatedStorageFile.GetUserStoreForApplication())
            {
                var tempFileName = fileName + ".temp";
                using (var fileStream = new IsolatedStorageFileStream(tempFileName, FileMode.Create, store))
                {
                    data.ToStream(fileStream);
                }
                store.CopyFile(tempFileName, fileName, true);
            }
#else
            var targetPath = EnsureParentDirectory(GetLocalPath(fileName));
            var tempPath = targetPath + ".temp";
            using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                data.ToStream(fileStream);
            }
            File.Copy(tempPath, targetPath, true);
            try { File.Delete(tempPath); } catch { }
#endif
        }
    }
}
