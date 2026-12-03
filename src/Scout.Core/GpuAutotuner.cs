namespace Scout.Core;

/// <summary>AIMD (Additive Increase / Multiplicative Decrease) sequence batch tuner
/// for GPU embedding execution. Scales concurrency up toward <see cref="MaxSequences"/>
/// while throughput improves within safe memory bounds, and halves immediately on
/// memory pressure or abrupt throughput degradation.</summary>
public sealed class AimdBatchTuner
{
    public const int DefaultMinSequences = 8;
    public const int DefaultInitialSequences = 16;
    public const int DefaultMaxSequences = 64;
    public const double MemoryPressureRatio = 0.80;
    public const double ThroughputDropRatio = 0.70;
    public const double ThroughputImprovementRatio = 1.02;

    readonly object gate = new();
    double? baselineThroughput;
    bool stabilizingAfterCut;

    public AimdBatchTuner(
        int minSequences = DefaultMinSequences,
        int initialSequences = DefaultInitialSequences,
        int maxSequences = DefaultMaxSequences)
    {
        if (minSequences < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(minSequences));
        }
        if (maxSequences < minSequences)
        {
            throw new ArgumentOutOfRangeException(nameof(maxSequences));
        }
        if (initialSequences < minSequences || initialSequences > maxSequences)
        {
            throw new ArgumentOutOfRangeException(nameof(initialSequences));
        }

        MinSequences = minSequences;
        InitialSequences = initialSequences;
        MaxSequences = maxSequences;
        CurrentMaxSequences = initialSequences;
    }

    public int MinSequences { get; }
    public int InitialSequences { get; }
    public int MaxSequences { get; }
    public int CurrentMaxSequences { get; private set; }
    public double? LastThroughputPerSecond { get; private set; }

    /// <summary>Records one completed batch observation and returns the updated
    /// maximum sequence batch size.</summary>
    public int ObserveBatch(int sequences, double elapsedMs, long memoryBytes, long memoryLimitBytes)
    {
        lock (gate)
        {
            if (sequences <= 0 || !double.IsFinite(elapsedMs) || elapsedMs <= 0)
            {
                return CurrentMaxSequences;
            }

            double throughput = sequences / (elapsedMs / 1000.0);
            LastThroughputPerSecond = throughput;

            bool memoryPressure = memoryLimitBytes > 0
                && memoryBytes > 0
                && memoryBytes > memoryLimitBytes * MemoryPressureRatio;
            if (memoryPressure)
            {
                CutLocked();
                return CurrentMaxSequences;
            }

            if (stabilizingAfterCut)
            {
                stabilizingAfterCut = false;
                baselineThroughput = throughput;
                return CurrentMaxSequences;
            }

            if (baselineThroughput is double previous && previous > 0)
            {
                if (throughput < previous * ThroughputDropRatio)
                {
                    CutLocked();
                    return CurrentMaxSequences;
                }

                if (throughput >= previous * ThroughputImprovementRatio)
                {
                    IncreaseLocked();
                    baselineThroughput = throughput;
                }

                return CurrentMaxSequences;
            }

            baselineThroughput = throughput;
            IncreaseLocked();
            return CurrentMaxSequences;
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            CurrentMaxSequences = InitialSequences;
            baselineThroughput = null;
            stabilizingAfterCut = false;
            LastThroughputPerSecond = null;
        }
    }

    void CutLocked()
    {
        CurrentMaxSequences = Math.Max(MinSequences, CurrentMaxSequences / 2);
        baselineThroughput = null;
        stabilizingAfterCut = true;
    }

    void IncreaseLocked()
    {
        int step = CurrentMaxSequences < 16 ? 4 : 8;
        CurrentMaxSequences = Math.Min(MaxSequences, CurrentMaxSequences + step);
    }
}
