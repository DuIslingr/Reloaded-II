namespace Reloaded.Mod.Installer.DependencyInstaller;

#nullable enable
/// <summary>
/// A class that splits up the reporting of progress into multiple "slices"; such that
/// multiple operations can be reported using one progress.
/// </summary>
public class ProgressSlicer
{
    private readonly IProgress<double>? _output;
    private readonly Dictionary<int, double> _splitTotals;

    private int _splitCount;

    /// <summary/>
    /// <param name="output">The progress instance to output the progress to.</param>
    public ProgressSlicer(IProgress<double>? output)
    {
        _output = output;
        _splitTotals = new Dictionary<int, double>();
    }

    /// <summary>
    /// Creates a slice, allowing to report part of the full (1.0)
    /// progress to the configured output as a 0.0 to 1.0 value.
    /// </summary>
    /// <param name="multiplier">
    ///     The amount of percent this slice is worth.
    ///     A value between 0.0 and 1.0, with 1.0 representing 100% of the progress.
    /// </param>
    public IProgress<double> Slice(double multiplier)
    {
        var index = _splitCount++;
        return new SliceProgress(this, index, multiplier);
    }

    // Records each report as it is made. Progress<T> would post it to the thread pool when there is no
    // synchronization context (CLI), where reports can run out of order and an older value can win.
    private class SliceProgress : IProgress<double>
    {
        private readonly ProgressSlicer _owner;
        private readonly int _index;
        private readonly double _multiplier;

        public SliceProgress(ProgressSlicer owner, int index, double multiplier)
        {
            _owner = owner;
            _index = index;
            _multiplier = multiplier;
        }

        public void Report(double value)
        {
            lock (_owner._splitTotals)
            {
                _owner._splitTotals[_index] = _multiplier * value;
                _owner._output?.Report(_owner._splitTotals.Values.Sum());
            }
        }
    }
}
#nullable disable