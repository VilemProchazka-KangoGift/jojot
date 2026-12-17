using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using JoJot.AvaloniaExperiment.Platform;
using JoJot.Resources;
using JoJot.Services;

namespace JoJot.AvaloniaExperiment;

public sealed partial class MainWindow
{
    internal static Func<string, bool>? DesktopHasWindow { get; set; }
    internal static Action<string, string>? DesktopReparent { get; set; }
    internal static Func<string, Task>? DesktopReloadTarget { get; set; }
    internal static Func<string, bool>? DesktopReserveTarget { get; set; }
    internal static Action<string>? DesktopReleaseTarget { get; set; }
    internal static Func<bool>? DesktopShutdownPending { get; set; }
    internal static Func<Task>? DesktopRefreshPending { get; set; }
    internal static Func<bool>? DesktopMatchingInProgress { get; set; }
    private static int _activeDesktopMoveChecks;
    internal static bool DesktopMoveCheckActive => _activeDesktopMoveChecks > 0;
    internal static Func<nint, string?> ReadWindowDesktop { get; set; } = VirtualDesktop.GetWindowDesktopId;
    internal static Func<nint, string, bool> DesktopMoveWindow { get; set; } = VirtualDesktop.TryMoveWindowToDesktop;
    private bool _desktopMoveChecking;
    private bool _desktopMoveInitialized;
    internal bool PlacementUnverified { get; private set; }

    internal void VerifyNewWindowPlacement(nint handle)
    {
        if (DesktopGuid == "default" || !Guid.TryParse(DesktopGuid, out _)) return;
        bool OnTarget() => string.Equals(ReadWindowDesktop(handle), DesktopGuid, StringComparison.OrdinalIgnoreCase);
        PlacementUnverified = !OnTarget() && (!DesktopMoveWindow(handle, DesktopGuid) || !OnTarget());
        if (PlacementUnverified) _ = WarnUnverifiedPlacementAsync();
    }

    private async Task WarnUnverifiedPlacementAsync()
    {
        try { await Ready; }
        catch { return; } // Startup reports its own error.
        if (PlacementUnverified && !_closing)
            ShowInfoToast(CoreLabel("Could not place this window on its desktop. Notes remain in their original session.",
                "Okno se nepodařilo umístit na správnou plochu. Poznámky zůstávají v původní relaci."));
    }

    private Func<string, Task>? _desktopMoveTargetChanged;

    internal void InitializeDesktopMovement()
    {
        if (_desktopMoveInitialized) return;
        _desktopMoveInitialized = true;
        Activated += CheckDesktopMove;
        Closed += (_, _) => Activated -= CheckDesktopMove;
    }

    internal void CheckForDesktopMovement() => CheckDesktopMove(this, EventArgs.Empty);
    internal Task NotifyDesktopMoveTargetAsync(string target) => _desktopMoveTargetChanged?.Invoke(target) ?? Task.CompletedTask;

    private async void CheckDesktopMove(object? sender, EventArgs args)
    {
        if (!_ready || _closing || DesktopGuid == "default") return;
        if (PlacementUnverified)
        {
            // A failed initial placement is not a user-initiated move.
            var actual = ReadWindowDesktop(TryGetPlatformHandle()?.Handle ?? 0);
            PlacementUnverified = !string.Equals(actual, DesktopGuid, StringComparison.OrdinalIgnoreCase);
            return;
        }
        if (_desktopMoveChecking)
        {
            try
            {
                var current = VirtualDesktop.GetWindowDesktopId(TryGetPlatformHandle()?.Handle ?? 0);
                if (current is not null && _desktopMoveTargetChanged is { } changed) await changed(current);
            }
            catch (Exception ex) { ReportError(ex); }
            return;
        }
        if (DesktopMatchingInProgress?.Invoke() == true) return;
        _desktopMoveChecking = true;
        _activeDesktopMoveChecks++;
        try
        {
            await Task.Delay(300);
            var handle = TryGetPlatformHandle()?.Handle ?? 0;
            var target = VirtualDesktop.GetWindowDesktopId(handle);
            if (target is null || target.Equals(DesktopGuid, StringComparison.OrdinalIgnoreCase)) return;
            await Task.Delay(200);
            var confirmed = VirtualDesktop.GetWindowDesktopId(handle);
            if (!string.Equals(target, confirmed, StringComparison.OrdinalIgnoreCase)) return;
            await ResolveDesktopMoveAsync(handle, target);
        }
        catch (Exception ex) { ReportError(ex); }
        finally
        {
            _desktopMoveChecking = false;
            _activeDesktopMoveChecks--;
        }
    }

    internal async Task ResolveDesktopMoveAsync(nint handle, string target)
    {
        await WaitForWindowIdleAsync();
        if (_closing || _closed) return;
        var source = DesktopGuid;
        if (handle != 0)
        {
            var current = ReadWindowDesktop(handle);
            if (current is null || current.Equals(source, StringComparison.OrdinalIgnoreCase)) return;
            target = current;
        }
        // Undo is still available until the modal takes input. Never commit a
        // pending deletion here while its restore button remains actionable.
        await FlushEditsAsync();
        if ((await PendingMoveStore.GetPendingMovesAsync()).Any(m => m.WindowId.Equals(source, StringComparison.OrdinalIgnoreCase)))
            return; // The Recovery panel owns the unresolved marker until it is reviewed.
        if (_closing || _closed) return;
        // A null destination marks an uncommitted Avalonia decision. WPF recovery skips it;
        // the target remains in memory until the atomic resolution commits and deletes the row.
        var marker = await PendingMoveStore.InsertPendingMoveAsync(source, source, null);
        ActiveMoveIds.Add(marker);
        try
        {
            if (DesktopRefreshPending is { } refreshPending) await refreshPending();
            if (_closing || _closed) return;
            if (handle != 0)
            {
                var current = ReadWindowDesktop(handle);
                if (current is null || current.Equals(source, StringComparison.OrdinalIgnoreCase))
                {
                    await PendingMoveStore.DeletePendingMoveAsync(source);
                    return;
                }
                target = current;
            }
            await ShowDesktopMoveDialogAsync(handle, source, target);
        }
        finally
        {
            _desktopMoveTargetChanged = null;
            ActiveMoveIds.Remove(marker);
            if (DesktopRefreshPending is { } refreshPendingAfterClose) await refreshPendingAfterClose();
        }
    }

    private void RetireMovedWindow()
    {
        // The modal flushed all source edits before the transaction. A second
        // flush could fail and reactivate a stale editor for the destination rows.
        _ready = false;
        StopEditorTimers();
        UpdateControls();
        if (ExperimentApp.ManagesStorageLifetime)
            while (_queuedNewTabs.TryDequeue(out var content))
                ExperimentApp.QueueCommand(new JoJot.Models.NewTabCommand(content, DesktopGuid));
        Close();
    }

    private async Task ShowDesktopMoveDialogAsync(nint handle, string source, string target)
    {
        var targetInfo = VirtualDesktop.GetDesktops().FirstOrDefault(d => d.Id.Equals(target, StringComparison.OrdinalIgnoreCase));
        var targetLabel = !string.IsNullOrEmpty(targetInfo?.Name) ? targetInfo.Name : targetInfo is null
            ? Strings.Drag_AnotherDesktop : string.Format(Strings.Drag_DesktopN, targetInfo.Index + 1);
        var message = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var hint = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var action = new Button();
        var back = new Button { Content = Strings.Drag_GoBack };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(action);
        buttons.Children.Add(back);
        var later = new Button { Content = CoreLabel("Review later", "Zkontrolovat později"), IsVisible = false };
        buttons.Children.Add(later);
        var body = new StackPanel { Margin = new Thickness(18), Spacing = 12 };
        var targetText = new TextBlock { Text = string.Format(Strings.Drag_MovedTo, targetLabel) };
        body.Children.Add(targetText);
        body.Children.Add(message);
        body.Children.Add(hint);
        body.Children.Add(buttons);
        var dialog = new Window { Title = "JoJot", Content = body, SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var resolved = false;
        var migrated = false;
        var reparented = false;
        var mergeChoice = false;
        var changing = false;
        var resolving = false;
        dialog.Closing += (_, e) =>
        {
            if (!resolved && (changing || resolving || migrated || !later.IsVisible) && DesktopShutdownPending?.Invoke() != true)
                e.Cancel = true;
        };
        later.Click += (_, _) =>
        {
            if (!changing && !resolving && !migrated && later.IsVisible)
                dialog.Close(); // Leave the pending marker and the original session intact.
        };
        void UpdateChoice()
        {
            var conflict = DesktopHasWindow?.Invoke(target) == true;
            mergeChoice = conflict;
            action.Content = conflict ? Strings.Drag_MergeNotes : Strings.Drag_KeepHere;
            message.Text = conflict ? Strings.Drag_ConflictMessage : Strings.Drag_KeepOrGoMessage;
        }
        UpdateChoice();
        _desktopMoveTargetChanged = current => resolving ? Task.CompletedTask : ChangeTargetAsync(current);
        async Task ChangeTargetAsync(string current)
        {
            if (changing || resolved || migrated) return;
            changing = true;
            try
            {
                if (current.Equals(source, StringComparison.OrdinalIgnoreCase))
                {
                    await PendingMoveStore.DeletePendingMoveAsync(source);
                    resolved = true;
                    dialog.Close();
                    return;
                }
                if (!current.Equals(target, StringComparison.OrdinalIgnoreCase))
                {

                    target = current;
                    targetInfo = VirtualDesktop.GetDesktops().FirstOrDefault(d => d.Id.Equals(target, StringComparison.OrdinalIgnoreCase));
                    targetLabel = !string.IsNullOrEmpty(targetInfo?.Name) ? targetInfo.Name : targetInfo is null
                        ? Strings.Drag_AnotherDesktop : string.Format(Strings.Drag_DesktopN, targetInfo.Index + 1);
                    targetText.Text = string.Format(Strings.Drag_MovedTo, targetLabel);
                    hint.Text = "";
                    back.Content = Strings.Drag_GoBack;
                }
                UpdateChoice();
            }
            finally { changing = false; }
        }
        action.Click += async (_, _) =>
        {
            if (changing || resolving || resolved) return;
            resolving = true;
            var reserved = false;
            var sourceReserved = false;
            var requestedTarget = target;
            try
            {
                action.IsEnabled = back.IsEnabled = false;
                if (DesktopReserveTarget is { } reserve)
                {
                    if (!reserve(source)) return;
                    sourceReserved = true;
                    if (!reserve(target)) return;
                    reserved = true;
                }
                if (!migrated)
                {
                    // The editor stayed usable while the pending marker was being written.
                    // Capture those edits now that the modal owns input, before target reload.
                    await FlushWindowAsync();
                    if (handle != 0)
                    {
                        var current = ReadWindowDesktop(handle);
                        if (current is null)
                        {
                            later.IsVisible = true;
                            hint.Text = Strings.Drag_RetryHint;
                            return;
                        }
                        if (!current.Equals(target, StringComparison.OrdinalIgnoreCase))
                        {
                            await ChangeTargetAsync(current);
                            return;
                        }
                    }
                    // Do not turn the displayed Keep decision into a Merge (or vice versa).
                    if (mergeChoice != (DesktopHasWindow?.Invoke(target) == true))
                    {
                        UpdateChoice();
                        return;
                    }
                    await DesktopMoveStore.ResolveAsync(source, target, mergeChoice, targetInfo?.Name, targetInfo?.Index);
                    // After commit the old note IDs belong to the destination.
                    // Defer source IPC until Closed replays it on a fresh owner.
                    _mergedIntoOtherWindow = mergeChoice;
                    migrated = true;
                    later.IsVisible = false;
                    // A disappearing live desktop may have been listed as an orphan while
                    // this window still owned it. Its notes now belong to the destination.
                    OrphanSessionResolved?.Invoke(source);
                }
                if (mergeChoice)
                {
                    if (DesktopReloadTarget is { } reload) await reload(target);
                    resolved = true;
                    dialog.Close();
                    RetireMovedWindow();
                    return;
                }
                if (!reparented)
                {
                    DesktopGuid = target;
                    DesktopReparent?.Invoke(source, target);
                    reparented = true;
                    UpdateDesktopTitle(targetInfo?.Name, targetInfo?.Index);
                }
                await ReloadNotesAsync();
                resolved = true;
                dialog.Close();
            }
            catch (Exception ex)
            {
                later.IsVisible = !migrated;
                if (migrated)
                {
                    action.Content = Strings.Drag_Retry;
                    back.Content = CoreLabel("Close window", "Zavřít okno");
                    hint.Text = CoreLabel("Notes were moved. Retry loading them or close this window and reopen JoJot.",
                        "Poznámky byly přesunuty. Zkuste je načíst znovu nebo zavřete okno a znovu otevřete JoJot.");
                }
                else hint.Text = ex.Message;
                ReportError(ex);
            }
            finally
            {
                if (reserved) DesktopReleaseTarget?.Invoke(requestedTarget);
                if (sourceReserved) DesktopReleaseTarget?.Invoke(source);
                resolving = false;
                action.IsEnabled = back.IsEnabled = true;
            }
        };
        back.Click += async (_, _) =>
        {
            if (changing || resolving || resolved) return;
            resolving = true;
            action.IsEnabled = back.IsEnabled = false;
            try
            {
                if (migrated)
                {
                    // The transaction committed after a full flush under the modal.
                    // Never write a stale selection or geometry over the new owner's.
                    resolved = true;
                    dialog.Close();
                    RetireMovedWindow();
                    return;
                }
                if (!DesktopMoveWindow(handle, source))
                {
                    later.IsVisible = true;
                    back.Content = Strings.Drag_Retry;
                    hint.Text = Strings.Drag_RetryHint;
                    return;
                }
                await PendingMoveStore.DeletePendingMoveAsync(source);
                resolved = true;
                dialog.Close();
            }
            catch (Exception ex)
            {
                later.IsVisible = !migrated;
                hint.Text = ex.Message;
                ReportError(ex);
            }
            finally
            {
                resolving = false;
                action.IsEnabled = back.IsEnabled = true;
            }
        };
        await dialog.ShowDialog(this);
    }
}
