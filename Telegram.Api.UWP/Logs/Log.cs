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
using Telegram.Api.Extensions;
using Telegram.Api.Helpers;
using Execute = Telegram.Api.Helpers.Execute;

namespace Telegram.Logs
{
    public class Log
    {
        private static readonly object _mutexLock = new object();
        private static readonly object _recentLock = new object();
        private static readonly List<string> _recentLogs = new List<string>(320);

        public static event Action<string> EntryAdded;

        public static List<string> GetRecentLogs()
        {
            lock (_recentLock)
            {
                return new List<string>(_recentLogs);
            }
        }

        public static bool IsPrivateBeta
        {
            get
            {
#if DEBUG
                return true;
#else
                return true;
#endif
            }
        }

        public static bool WriteSync { get; set; }

        public static bool IsEnabled
        {
            get { return IsPrivateBeta; }
        }

        public static void Write(string str, Action callback = null)
        {
            if (!IsEnabled)
            {
                return;
            }

            if (WriteSync)
            {
                WriteInternal(str, callback);
            }
            else
            {
                Execute.BeginOnThreadPool(() =>
                {
                    WriteInternal(str, callback);
                });
            }
        }

        public static void SyncWrite(string str, Action callback = null)
        {
            if (!IsEnabled)
            {
                return;
            }

            WriteInternal(str, callback);
        }

        private static readonly object _fileSyncRoot = new object();

        private static void WriteInternal(string str, Action callback = null)
        {
            var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            var line = string.Format("{0} {1}", timestamp, str);

            lock (_recentLock)
            {
                _recentLogs.Add(line);
                if (_recentLogs.Count > 300)
                {
                    _recentLogs.RemoveAt(0);
                }
            }

            try
            {
                var handler = EntryAdded;
                if (handler != null) handler(line);
            }
            catch { }

            lock (_mutexLock)
            {
                FileUtils.Write(_fileSyncRoot, DirectoryName, FileName, line + Environment.NewLine);
            }
            callback.SafeInvoke();
        }

        private const string DirectoryName = "Logs";

        public static string FileName
        {
            get { return DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".txt"; }
        }

        public static void CopyTo(string fileName, Action<string> callback)
        {
            Execute.BeginOnThreadPool(() =>
            {
                lock (_mutexLock)
                {
                    FileUtils.CopyLog(_fileSyncRoot, DirectoryName, FileName, fileName, IsEnabled);
                }

                callback.SafeInvoke(fileName);
            });
        }

        public static void Clear(Action callback)
        {
            lock (_recentLock)
            {
                _recentLogs.Clear();
            }

            Execute.BeginOnThreadPool(() =>
            {
                lock (_mutexLock)
                {
                    FileUtils.Clear(_fileSyncRoot, DirectoryName);
                }

                callback.SafeInvoke();
            });
        }
    }
}
