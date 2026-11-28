namespace Intoner.Services.Loading;

internal enum LoadPhase
{
    Waiting,
    Running,
    Ready,
    Failed,
}

/// <summary> exposes the lifecycle shared by independently loadable services </summary>
internal interface ILoadOperation
{
    /// <summary> gets the current load status with progress normalized between zero and one </summary>
    LoadStatus Status { get; }

    /// <summary> starts loading if it has not already started </summary>
    void EnsureLoaded();
}

/// <summary> describes the visible state of one load operation </summary>
internal readonly record struct LoadStatus(LoadPhase Phase, string Message, double Progress)
{
    /// <summary> overrides the default estimate when the required work is known </summary>
    public double? EstimatedMilliseconds { get; init; }

    public bool IsReady
        => Phase == LoadPhase.Ready;

    public bool HasFailed
        => Phase == LoadPhase.Failed;

    public LoadStatus WithProgress(double progress)
        => this with { Progress = LoadProgress.Normalize(progress) };
}

/// <summary> starts and combines any number of weighted load operations without owning their lifetime </summary>
internal sealed class LoadGroup : ILoadOperation
{
    private readonly (ILoadOperation Operation, double EstimatedMilliseconds)[] _operations;

    public LoadGroup(params (ILoadOperation Operation, double EstimatedMilliseconds)[] operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        if (operations.Length == 0)
        {
            throw new ArgumentException("load group requires at least one operation", nameof(operations));
        }

        _operations = ((ILoadOperation Operation, double EstimatedMilliseconds)[])operations.Clone();
        double totalWeight = 0d;
        foreach ((ILoadOperation operation, double weight) in _operations)
        {
            if (operation is null)
            {
                throw new ArgumentException("load group operations cannot contain null", nameof(operations));
            }

            ValidateWeight(weight);
            totalWeight += weight;
            if (!double.IsFinite(totalWeight))
            {
                throw new ArgumentOutOfRangeException(nameof(operations), "combined load weight must be finite");
            }
        }
    }

    public LoadStatus Status
    {
        get
        {
            double weightedProgress = 0d;
            double totalWeight = 0d;
            LoadStatus firstIncomplete = default;
            LoadStatus firstFailure = default;
            LoadStatus last = default;
            bool hasIncomplete = false;
            bool hasFailure = false;

            foreach ((ILoadOperation operation, double estimatedMilliseconds) in _operations)
            {
                LoadStatus status = operation.Status;
                if (!double.IsFinite(status.Progress) || status.Progress < 0d || status.Progress > 1d)
                {
                    throw new InvalidOperationException("load operation reported progress outside the normalized range");
                }

                double weight = status.EstimatedMilliseconds ?? estimatedMilliseconds;
                ValidateWeight(weight);
                totalWeight += weight;
                last = status;
                weightedProgress += status.Progress * weight;
                if (!hasFailure && status.HasFailed)
                {
                    firstFailure = status;
                    hasFailure = true;
                }

                if (!hasIncomplete && !status.IsReady)
                {
                    firstIncomplete = status;
                    hasIncomplete = true;
                }
            }

            LoadStatus current = last;
            if (hasFailure)
            {
                current = firstFailure;
            }
            else if (hasIncomplete)
            {
                current = firstIncomplete;
            }

            ValidateWeight(totalWeight);
            return current.WithProgress(weightedProgress / totalWeight) with { EstimatedMilliseconds = totalWeight };
        }
    }

    public void EnsureLoaded()
    {
        foreach ((ILoadOperation operation, _) in _operations)
        {
            operation.EnsureLoaded();
        }
    }

    private static void ValidateWeight(double weight)
    {
        if (!double.IsFinite(weight) || weight <= 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(weight), "load weight must be positive and finite");
        }
    }
}
