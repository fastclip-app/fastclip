using System.Collections.Concurrent;

namespace FastClip.UI;

/// <summary>Фоновый поток со своим соединением только для чтения. Поток интерфейса к базе не обращается.</summary>
public sealed class Worker
{
    readonly BlockingCollection<Action<Store>> _q = [];

    public Worker(string dir, string name) => new Thread(() =>
    {
        Store? s = null;
        foreach (var a in _q.GetConsumingEnumerable())
        {
            for (int i = 0; s is null; i++)
                try { s = new Store(dir, readOnly: true); } catch (DbException e) { if (i == 0) Log.Write("жду базу: " + e.Message); Thread.Sleep(200); }
            a(s);
        }
    }) { IsBackground = true, Name = name }.Start();

    public Task<T> Run<T>(Func<Store, T> f)
    {
        var t = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _q.Add(s => { try { t.SetResult(f(s)); } catch (Exception e) { t.SetException(e); } });
        return t.Task;
    }
}
