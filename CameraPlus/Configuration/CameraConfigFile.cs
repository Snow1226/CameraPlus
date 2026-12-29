using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CameraPlus.Configuration
{
    // Save and Poll run on Unity's main thread. Workers only handle immutable text and files.
    internal sealed class CameraConfigFile : IDisposable
    {
        private static readonly object QueueLock = new object();
        private static Task _tail = Task.CompletedTask;
        private readonly string _path;
        private FileSystemWatcher _watcher;
        private Task _write = Task.CompletedTask;
        private Task<string> _read;
        private string _lastContent;
        private int _changed;
        private float _readAfter;

        internal CameraConfigFile(string path) => _path = path;

        internal static void Flush()
        {
            Task pending;
            lock (QueueLock) pending = _tail;
            pending.GetAwaiter().GetResult();
        }

        internal void Watch()
        {
            if (_watcher != null) return;
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(_path), Path.GetFileName(_path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName
            };
            _watcher.Changed += MarkChanged;
            _watcher.Created += MarkChanged;
            _watcher.Renamed += MarkChanged;
            _watcher.EnableRaisingEvents = true;
        }

        private void MarkChanged(object sender, FileSystemEventArgs args)
            => Interlocked.Exchange(ref _changed, 1);

        internal void Save(string json)
        {
            _read = null; // A read started before this save is obsolete.
            lock (QueueLock)
            {
                _write = _tail = _tail.ContinueWith(_ => Write(json), TaskScheduler.Default);
            }
        }

        private void Write(string json)
        {
            try
            {
                if (json == _lastContent && File.Exists(_path) && File.ReadAllText(_path) == json)
                    return;
                string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, json);
                    if (File.Exists(_path)) File.Replace(temp, _path, null);
                    else File.Move(temp, _path);
                    _lastContent = json;
                }
                finally
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Error($"Failed to save {_path}: {ex}");
            }
        }

        private string Read()
        {
            try
            {
                if (!File.Exists(_path)) return null;
                using (var stream = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                    return reader.ReadToEnd();
            }
            catch (IOException) { Interlocked.Exchange(ref _changed, 1); return null; }
            catch (UnauthorizedAccessException ex) { Plugin.Log.Error($"Cannot read {_path}: {ex}"); return null; }
        }

        internal string Poll(float now)
        {
            if (Interlocked.Exchange(ref _changed, 0) != 0)
            {
                _readAfter = now + 0.1f;
                _read = null;
            }
            if (!_write.IsCompleted) return null;
            if (_readAfter > 0 && now >= _readAfter)
            {
                _readAfter = 0;
                _read = Task.Run(Read);
            }
            if (_read == null || !_read.IsCompleted) return null;
            string json = _read.GetAwaiter().GetResult();
            _read = null;
            if (json == null || json == _lastContent) return null;
            _lastContent = json;
            return json;
        }

        public void Dispose()
        {
            _watcher?.Dispose();
            _watcher = null;
        }
    }
}
