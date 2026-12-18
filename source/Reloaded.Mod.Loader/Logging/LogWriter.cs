using System.Text;
using Environment = System.Environment;

namespace Reloaded.Mod.Loader.Logging;

/// <summary>
/// Basic logger writer used for storing crash logs.
/// </summary>
public class LogWriter : IDisposable
{
    private const int MaxBufferLength = 1000;

    /// <summary>
    /// Gets the path to which the log will be flushed to.
    /// </summary>
    public string FlushPath { get; }

    private Timer _autoFlushThread;
    private StreamWriter  _textStream;
    private Logger        _logger;
    private List<string>  _logItems;
    private StringBuilder _writeCache = new();
    private bool          _disposed;

    /// <summary>
    /// Intercepts logs from the console and provides the ability to flush them to a file in the event of a crash.
    /// </summary>
    /// <param name="logger">The logger to intercept logs from.</param>
    /// <param name="outputDir">The directory to which the log is output to.</param>
    public LogWriter(Logger logger, string outputDir)
    {
        var executableName    = Path.GetFileNameWithoutExtension(Environment.GetCommandLineArgs()[0]);
        var universalDateTime = DateTime.UtcNow.ToString("yyyy-MM-dd HH.mm.ss");
        Directory.CreateDirectory(outputDir);

        _logItems = new List<string>(MaxBufferLength + 1);
        _logger  = logger;
        _logger.OnWrite += OnWrite;
        _logger.OnWriteLine += OnWriteLine;

        // Add integer to file path in case there is another instance of same process launched at the same time.
        // CreateNew reserves the name atomically; checking File.Exists first would race with the other instance.
        for (int x = 0; x < short.MaxValue; x++)
        {
            var filePath = x == 0 ? 
                Path.Combine(outputDir, $"{universalDateTime} ~ {executableName}.txt") :
                Path.Combine(outputDir, $"{universalDateTime} ~ {executableName} [{x}].txt");

            try
            {
                _textStream = new StreamWriter(new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
                FlushPath = filePath;
                break;
            }
            catch (IOException) when (File.Exists(filePath))
            {
                // Taken by another instance; try the next name.
            }
        }

        if (FlushPath == null) 
            return;

        _textStream.AutoFlush = false;
        _autoFlushThread = new Timer(AutoFlush, null, TimeSpan.FromMilliseconds(0), TimeSpan.FromMilliseconds(250));
    }

    /// <summary>
    /// Note: The default value of 250ms per potential flush should fit within the time limit provided for applications to close up, e.g. Console Control Handlers (SetConsoleCtrlHandler).
    ///       Flushing periodically is also prone to power loss or forced kills via TerminateProcess() etc.
    /// </summary>
    private void AutoFlush(object state) => FlushCore(false);

    /// <summary>
    /// Flushes the current contents of the log, including text written without a line ending yet.
    /// </summary>
    public void Flush() => FlushCore(true);

    [MethodImpl(MethodImplOptions.Synchronized)]
    private void FlushCore(bool includePendingWrite)
    {
        if (includePendingWrite && _writeCache.Length > 0)
        {
            _logItems.Add($"[{DateTime.Now:HH:mm:ss}] {_writeCache}");
            _writeCache.Clear();
        }

        if (_logItems.Count <= 0) 
            return;

        try
        {
            foreach (var item in _logItems)
                _textStream?.WriteLine(item);

            _textStream?.Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            // This also runs on the timer thread, where an exception would end the process.
            // Stop writing to the file (e.g. disk full or removed) and carry on.
            DisableFileLogging();
            _logger.WriteLineAsync($"[{nameof(LogWriter)}] Writing the log file failed, file logging stopped: {ex.Message}", _logger.ColorWarning);
        }

        _logItems.Clear();
    }

    private void DisableFileLogging()
    {
        _autoFlushThread?.Dispose();
        try { _textStream?.Dispose(); }
        catch (Exception) { /* Buffered data can't be written either. */ }
        _textStream = null;
    }

    [MethodImpl(MethodImplOptions.Synchronized)]
    private void OnWrite(object sender, (string text, Color color) e)
    {
        _writeCache.Append(e.text);
    }

    [MethodImpl(MethodImplOptions.Synchronized)]
    private void OnWriteLine(object sender, (string text, Color color) e)
    {
        if (_logItems.Count == MaxBufferLength)
            FlushCore(false);

        if (_writeCache.Length == 0)
        {
            _logItems.Add($"[{DateTime.Now:HH:mm:ss}] {e.text}");
        }
        else
        {
            _logItems.Add($"[{DateTime.Now:HH:mm:ss}] {$"{_writeCache}{e.text}"}");
            _writeCache.Clear();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _logger.OnWrite -= OnWrite;
        _logger.OnWriteLine -= OnWriteLine;

        _autoFlushThread?.Dispose();

        // Flushes hold the same lock, so a timer callback still running finishes before the
        // stream is closed, and one that starts afterwards finds no stream.
        lock (this)
        {
            if (_disposed)
                return;

            _disposed = true;

            // Write what is still buffered, then close the file.
            FlushCore(true);
            try { _textStream?.Dispose(); }
            catch (Exception) { /* Nothing more can be saved. */ }
            _textStream = null;
        }
    }
}