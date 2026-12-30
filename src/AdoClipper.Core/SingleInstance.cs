namespace AdoClipper.Core;

/// <summary>Stops two copies of AdoClipper from writing into the same buffer folder at the same time.</summary>
public sealed class SingleInstance : IDisposable
{
    private Mutex? _mutex;
    private FileStream? _lock;
    public bool IsOwner { get; private set; }

    private SingleInstance() { }

    public static SingleInstance TryAcquire(string name)
    {
        var inst = new SingleInstance();
        try
        {
            if (OperatingSystem.IsWindows())
            {
                inst._mutex = new Mutex(true, "Global\\" + name, out bool created);
                inst.IsOwner = created;
            }
            else
            {
                var path = Path.Combine(Path.GetTempPath(), name + ".lock");
                try
                {
                    inst._lock = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    inst.IsOwner = true;
                }
                catch (IOException) { inst.IsOwner = false; }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Single-instance check failed: {ex.Message}");
            inst.IsOwner = true; // never block the app because of a lock problem
        }
        return inst;
    }

    public void Dispose()
    {
        try { if (IsOwner) _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        try { _lock?.Dispose(); } catch { }
        _mutex = null; _lock = null; IsOwner = false;
    }
}
