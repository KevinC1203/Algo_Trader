namespace AlgoTrader.Domain.State;

/// <summary>
/// PowerLanguage <c>var</c> versus <c>var: intrabarpersist</c>.
/// A normal variable is restored to its bar-open value before every intrabar update.
/// An intrabarpersist variable keeps mutations across those updates.
/// PowerLanguage <c>intrabarpersist</c> variables are stored this way. IOG fills are Phase 1 batch 2;
/// the state rule is part of the domain now so both engines share it.
/// </summary>
public sealed class IntrabarVariable<T>
{
    private T _current;
    private T _barOpen;

    public IntrabarVariable(T initial, bool intrabarPersist = false)
    {
        _current = initial;
        _barOpen = initial;
        IntrabarPersist = intrabarPersist;
    }

    public bool IntrabarPersist { get; }

    public T Value
    {
        get => _current;
        set => _current = value;
    }

    /// <summary>Call before each intrabar calculation, including the first update of the bar.</summary>
    public void BeginUpdate()
    {
        if (!IntrabarPersist)
        {
            _current = _barOpen;
        }
    }

    /// <summary>Call once when the bar closes. The next bar opens from this value.</summary>
    public void CommitBar()
    {
        _barOpen = _current;
    }
}
