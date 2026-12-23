using System.Globalization;
using Prism.Agents.Storage;

namespace Prism.Agents.Models;

/// <summary>The token and cost budget of a run, or of the tree of runs it belongs to (design 04, section 6; design 05, section 2; ORC-4), as
/// <see cref="BudgetChatClient"/> spends it: before a call it reserves the estimated prompt and the maximum output, and after the call it
/// settles the reservation with the usage that the gateway reported. It is held in memory and restored from the run's totals, so a resumed run
/// starts from what its committed steps used. Safe for concurrent calls: reservations are what keep two calls of one tree from spending the
/// same tokens twice.</summary>
/// <remarks>Unknown is not free (design 05, section 6): a call whose tokens or cost were not reported keeps its reservation charged.</remarks>
internal sealed class ModelBudget
{
    private readonly Lock _gate = new();
    private long _usedTokens;
    private decimal _usedCost;
    private long _reservedTokens;
    private decimal _reservedCost;
    private int _open;

    /// <summary>Creates a budget.</summary>
    /// <param name="maxTokens">The most input and output tokens.</param>
    /// <param name="maxCost">The most cost, or null where the run has no cost budget.</param>
    /// <param name="usedTokens">The tokens already used, from the run's totals.</param>
    /// <param name="usedCost">The cost already incurred, from the run's totals.</param>
    public ModelBudget(long maxTokens, decimal? maxCost, long usedTokens = 0, decimal usedCost = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(usedTokens);
        if (maxCost is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCost), maxCost, "A cost budget is not negative.");
        }

        MaxTokens = maxTokens;
        MaxCost = maxCost;
        _usedTokens = usedTokens;
        _usedCost = usedCost;
    }

    /// <summary>The budget of a run with these limits, restored from its record's totals.</summary>
    /// <param name="limits">The run's limits.</param>
    /// <param name="totals">The run's record, whose totals were committed with its steps; none for a new run.</param>
    /// <returns>The budget.</returns>
    public static ModelBudget For(RunLimits limits, RunRecord? totals = null)
    {
        ArgumentNullException.ThrowIfNull(limits);
        return new ModelBudget(limits.MaxTokens, limits.MaxCost, totals is null ? 0 : totals.InputTokens + totals.OutputTokens, totals?.Cost ?? 0);
    }

    public long MaxTokens { get; }

    public decimal? MaxCost { get; }

    /// <summary>The tokens used by settled calls.</summary>
    public long UsedTokens
    {
        get
        {
            lock (_gate)
            {
                return _usedTokens;
            }
        }
    }

    /// <summary>The cost of settled calls.</summary>
    public decimal UsedCost
    {
        get
        {
            lock (_gate)
            {
                return _usedCost;
            }
        }
    }

    /// <summary>What neither a settled call nor an open reservation holds.</summary>
    public long RemainingTokens
    {
        get
        {
            lock (_gate)
            {
                return MaxTokens - _usedTokens - _reservedTokens;
            }
        }
    }

    /// <summary>The cost left, or null where the run has no cost budget.</summary>
    public decimal? RemainingCost
    {
        get
        {
            lock (_gate)
            {
                return MaxCost - _usedCost - _reservedCost;
            }
        }
    }

    /// <summary>Reservations not yet settled or released.</summary>
    public int OpenReservations
    {
        get
        {
            lock (_gate)
            {
                return _open;
            }
        }
    }

    /// <summary>Reserves what a call may use, or refuses it when the budget cannot cover it: a call that is refused reaches no provider.</summary>
    /// <param name="tokens">The estimated prompt and the maximum output.</param>
    /// <param name="cost">The estimated cost, or null where the models have no price.</param>
    /// <returns>The reservation, to settle or release.</returns>
    /// <exception cref="AgentException"><c>run.token_budget</c>, <c>run.cost_budget</c>, or <c>limits.cost_unpriced</c> for a run with a
    /// cost budget whose model has no price.</exception>
    public ModelBudgetReservation Reserve(long tokens, decimal? cost)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tokens);
        lock (_gate)
        {
            var remaining = MaxTokens - _usedTokens - _reservedTokens;
            if (tokens > remaining)
            {
                throw Refusal(AgentErrorCodes.RunTokenBudget,
                    $"The model call needs up to {Show(tokens)} tokens (the estimated prompt and the maximum output), and the run has {Show(Math.Max(remaining, 0))} of its {Show(MaxTokens)} left.",
                    tokens, Math.Max(remaining, 0), MaxTokens);
            }

            if (MaxCost is { } maxCost)
            {
                var left = maxCost - _usedCost - _reservedCost;
                if (cost is null)
                {
                    throw Refusal(AgentErrorCodes.LimitsCostUnpriced,
                        "The run has a cost budget, and a model it could be answered from has no price, so the cost of the call cannot be bounded.", tokens, left, maxCost);
                }

                if (cost > left)
                {
                    throw Refusal(AgentErrorCodes.RunCostBudget,
                        $"The model call may cost up to {Show(cost.Value)}, and the run has {Show(Math.Max(left, 0))} of its cost budget of {Show(maxCost)} left.",
                        cost.Value, Math.Max(left, 0), maxCost);
                }
            }

            _reservedTokens += tokens;
            _reservedCost += cost ?? 0;
            _open++;
            return new ModelBudgetReservation(this, tokens, cost ?? 0);
        }
    }

    internal void Settle(ModelBudgetReservation reservation, StepUsage usage)
    {
        lock (_gate)
        {
            Close(reservation);
            _usedTokens += usage.InputTokens is { } input && usage.OutputTokens is { } output ? input + output : reservation.Tokens;
            _usedCost += usage.Cost ?? reservation.Cost;
        }
    }

    internal void Release(ModelBudgetReservation reservation)
    {
        lock (_gate)
        {
            Close(reservation);
        }
    }

    private void Close(ModelBudgetReservation reservation)
    {
        _reservedTokens -= reservation.Tokens;
        _reservedCost -= reservation.Cost;
        _open--;
    }

    private static AgentException Refusal(string code, string message, object needed, object remaining, object limit) =>
        new(AgentErrorCatalogue.Create(code, message, metadata: new Dictionary<string, object?> { ["needed"] = needed, ["remaining"] = remaining, ["limit"] = limit }));

    private static string Show(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Show(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>What one call holds of a <see cref="ModelBudget"/> until it settles: with the usage reported, or by its release when the call
/// failed. Settling or releasing it a second time does nothing.</summary>
internal sealed class ModelBudgetReservation
{
    private readonly ModelBudget _budget;
    private int _closed;

    internal ModelBudgetReservation(ModelBudget budget, long tokens, decimal cost)
    {
        _budget = budget;
        Tokens = tokens;
        Cost = cost;
    }

    public long Tokens { get; }

    public decimal Cost { get; }

    /// <summary>Settles with the usage of the call: the reservation is replaced by what was used.</summary>
    /// <param name="usage">The usage of the call.</param>
    public void Settle(StepUsage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            _budget.Settle(this, usage);
        }
    }

    /// <summary>Gives the reservation back: the call failed, and nothing it used reaches the step.</summary>
    public void Release()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            _budget.Release(this);
        }
    }
}
