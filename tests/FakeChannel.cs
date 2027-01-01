namespace Lux.Tests;

/// <summary>Nachgestellter Monitor: antwortet erst, wenn der Test es erlaubt.</summary>
sealed class FakeChannel(int current = 40, int max = 100, bool answers = true) : IDdcChannel
{
    int inUse;

    public ManualResetEventSlim Ready { get; } = new(true);
    public List<int> Written { get; } = [];
    public int Saves { get; private set; }
    public bool Disposed { get; private set; }
    public bool Overlapped { get; private set; }

    public bool TryRead(out int value, out int scale)
    {
        Enter();
        Ready.Wait(TimeSpan.FromSeconds(5));
        (value, scale) = (current, max);
        Interlocked.Decrement(ref inUse);
        return answers;
    }

    public bool TryWrite(int value)
    {
        Enter();
        Written.Add(value);
        Interlocked.Decrement(ref inUse);
        return true;
    }

    public void Save()
    {
        Enter();
        Saves++;
        Interlocked.Decrement(ref inUse);
    }

    public void Dispose() => Disposed = true;

    void Enter() => Overlapped |= Interlocked.Increment(ref inUse) > 1 || Disposed;
}
