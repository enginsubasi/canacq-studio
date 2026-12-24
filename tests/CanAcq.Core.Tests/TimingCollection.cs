namespace CanAcq.Core.Tests;

/// <summary>Tests that depend on real time run alone, because parallel tests would delay their threads.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingCollection
{
    public const string Name = "Timing";
}
