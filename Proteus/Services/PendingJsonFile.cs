using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Proteus.Services;

/// <summary>
/// One JSON store on disk, written whole. A snapshot stays owed until it is on disk, so a failed write is tried again by
/// the next save or flush, and a newer snapshot always replaces an older owed one: an older one never lands last.
/// </summary>
/// <param name="failed">Told what failed ("save" or "copy") and why; nothing here throws for a file error.</param>
/// <param name="beforeWrite">Runs under the write gate before each write; false leaves the save owed.</param>
internal sealed class PendingJsonFile(string path, Action<string, Exception> failed, Func<bool>? beforeWrite = null)
{
    /// <summary>The retry budget on the framework thread, where <see cref="PenumbraModMeta.AtomicWrite(string, string, int)"/>'s
    /// waits are frozen frames: about 150 ms, not its default 1.55 s.</summary>
    internal const int FrameworkRetries = 2;

    private readonly object writeGate = new();
    private string? owed;

    /// <summary>Write on a background task.</summary>
    public void Later(string json)
    {
        Interlocked.Exchange(ref owed, json);
        Task.Run(() => Flush());
    }

    /// <summary>Write before returning, within <see cref="FrameworkRetries"/>. False when it is not on disk; it stays owed.</summary>
    public bool Now(string json)
    {
        Interlocked.Exchange(ref owed, json);
        return Flush(FrameworkRetries);
    }

    /// <summary>Write a snapshot still owed. True when there was none, or it is now on disk.</summary>
    public bool Flush(int maxRetries = 5)
    {
        lock (writeGate)
        {
            var json = Volatile.Read(ref owed);
            if (json == null) return true;
            if (beforeWrite?.Invoke() == false) return false;
            try { PenumbraModMeta.AtomicWrite(path, json, maxRetries); }
            catch (Exception ex) { failed("save", ex); return false; }
            // Only this snapshot is done: a newer one set meanwhile stays owed, and its own flush writes it.
            Interlocked.CompareExchange(ref owed, null, json);
            return true;
        }
    }

    /// <summary>
    /// Copy the file as it is on disk to <paramref name="copyPath"/>, replacing the copy there; a failed copy leaves that one
    /// whole. An owed save is not written first. True when the copy is made, or there is no file to copy.
    /// </summary>
    public bool KeepCopy(string copyPath)
    {
        lock (writeGate)
        {
            var tmp = copyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                if (!File.Exists(path)) return true;
                File.Copy(path, tmp);
                File.Move(tmp, copyPath, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                try { File.Delete(tmp); } catch { /* best effort */ }
                failed("copy", ex);
                return false;
            }
        }
    }
}
