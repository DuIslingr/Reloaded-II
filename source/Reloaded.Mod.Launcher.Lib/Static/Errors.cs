using System.Collections.Concurrent;
using System.Windows;

namespace Reloaded.Mod.Launcher.Lib.Static;

/// <summary>
/// Utilities for easier exception handling.
/// </summary>
public static class Errors
{
    // Errors raised before the UI is ready (e.g. a reset configuration in IoC's static constructor) are shown once it is.
    private static readonly ConcurrentQueue<(Exception Exception, string Message)> PendingErrors = new();

    /// <summary>
    /// Handles a generic thrown exception.
    /// </summary>
    public static void HandleException(Exception ex, string message = "")
    {
        if (Debugger.IsAttached)
            Debugger.Break();
        else
        {
            // ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            var canDisplayMessageBox = Actions.DisplayMessagebox != null;
            var hasSynchronizationContext = Actions.SynchronizationContext != null;
            var isUiInitialized = hasSynchronizationContext && canDisplayMessageBox;
            // ReSharper restore ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (!isUiInitialized)
            {
                PendingErrors.Enqueue((ex, message));
                return;
            }

            var errorMessage = $"{message}{ex.Message}\n\n{Resources.ErrorViewDetails.Get()}";
            bool userWantsToSeeStackTrace;

            // Just in case of an error before proper UI init.
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (canDisplayMessageBox)
            {
                userWantsToSeeStackTrace = Actions.DisplayMessagebox!.Invoke(
                    Resources.ErrorUnknown.Get(),
                    errorMessage,
                    new Actions.DisplayMessageBoxParams
                    {
                        Type = Actions.MessageBoxType.OkCancel
                    });
            }
            else
            {
                var result = MessageBox.Show(
                    errorMessage,
                    Resources.ErrorUnknown.Get(), 
                    MessageBoxButton.YesNo, 
                    MessageBoxImage.Error);
                
                userWantsToSeeStackTrace = (result == MessageBoxResult.Yes);
            }

            if (!userWantsToSeeStackTrace)
                return;

            // The error handler must not throw itself: a failure to write or open the log only loses the details view.
            try { CreateAndOpenLogFile(ex, Path.Combine(Paths.LauncherErrorsPath, $"{DateTime.UtcNow:yyyy-MM-dd HH.mm.ss}.txt")); }
            catch (Exception logError) { Debug.WriteLine($"Failed to write or open the error log: {logError}"); }
        }
    }

    /// <summary>
    /// Shows errors that were reported before the UI was initialised.
    /// Call once <see cref="Actions.DisplayMessagebox"/> and <see cref="Actions.SynchronizationContext"/> are set.
    /// </summary>
    public static void ShowPendingErrors()
    {
        while (PendingErrors.TryDequeue(out var pending))
            HandleException(pending.Exception, pending.Message);
    }

    /// <summary>
    /// Creates and opens a log file with exception details.
    /// </summary>
    private static void CreateAndOpenLogFile(Exception ex, string logPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        var text = $"{Resources.ErrorStacktraceTitle.Get()}\n" +
                   $"{Resources.ErrorStacktraceSubtitle.Get()}\n" +
                   $"-------------\n" +
                   $"Exception:\n" +
                   $"{ex.Message}\n" +
                   $"Stacktrace:\n" +
                   $"{ex.StackTrace}";
        File.WriteAllText(logPath, text);
        
        ProcessStartInfo logFile = new()
        {
            FileName = logPath,
            UseShellExecute = true
        };
        Process.Start(logFile);
    }
}