using Ferry.Core;
using Ferry.Core.Queue;
using Microsoft.UI.Xaml;

namespace Ferry.App.Services;

/// <summary>Something asked of the queue, with a dialog that says why when it can't be done.</summary>
public static class QueueActions
{
    public static async Task RunAsync(XamlRoot root, IDownloadQueue? queue, Func<IDownloadQueue, Task> action)
    {
        if (queue is null)
            return;
        try
        {
            await action(queue);
        }
        catch (Exception e) when (e is StageException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowErrorAsync(root, "That didn't work", e.Message);
        }
    }
}
