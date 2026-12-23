using JoJot.Models;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class IpcRoutingTests
{
    [Fact]
    public void ExplicitTargetsDoNotQueryCurrentDesktopAndOnlyNewTabCarriesContent()
    {
        var tab = new NewTabCommand("prefill", "target");
        var pending = new Queue<IpcMessage>([new ShowDesktopCommand("other"), tab, new NewTabCommand(null, "default")]);
        var delivered = new List<ExperimentApp.IpcRoute>();
        ExperimentApp.DrainPendingCommands(pending, () => throw new InvalidOperationException("Unexpected fallback"),
            _ => false, delivered.Add);

        Assert.Empty(pending);
        Assert.Equal(["other", "target", "default"], delivered.Select(r => r.Desktop));
        Assert.Null(delivered[0].NewTab);
        Assert.Equal(tab, delivered[1].NewTab);
        Assert.Equal(new NewTabCommand(null, "default"), delivered[2].NewTab);
        Assert.True(delivered[0].ShouldSwitchDesktop(placementUnverified: false));
        Assert.True(delivered[1].ShouldSwitchDesktop(placementUnverified: false));
        Assert.False(delivered[2].ShouldSwitchDesktop(placementUnverified: false));
        Assert.All(delivered, route => Assert.False(route.ShouldSwitchDesktop(placementUnverified: true)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ImplicitNewTabStaysOnFirstDesktopWhileActivationFollowsTheUser(string? desktop)
    {
        var pending = new Queue<IpcMessage>([new ActivateCommand(), new NewTabCommand("draft", desktop),
            new ShowDesktopCommand("busy"), new NewTabCommand("other note", "ready")]);
        var delivered = new List<ExperimentApp.IpcRoute>();
        ExperimentApp.DrainPendingCommands(pending, () => "busy", id => id == "busy", delivered.Add);

        Assert.Equal("ready", Assert.Single(delivered).Desktop);
        Assert.Equal<IpcMessage>([new ActivateCommand(), new NewTabCommand("draft", "busy"), new ShowDesktopCommand("busy")],
            pending.ToArray());
        delivered.Clear();
        ExperimentApp.DrainPendingCommands(pending, () => "current", _ => false, delivered.Add);

        Assert.Empty(pending);
        Assert.Equal(["current", "busy", "busy"], delivered.Select(r => r.Desktop));
        Assert.False(delivered[0].ShouldSwitchDesktop(placementUnverified: false));
        Assert.Null(delivered[0].NewTab);
        Assert.Equal(new NewTabCommand("draft", "busy"), delivered[1].NewTab);
        Assert.Null(delivered[2].NewTab);
        Assert.True(delivered[2].ShouldSwitchDesktop(placementUnverified: false));
    }

    [Fact]
    public void CommandsQueuedDuringDispatchWaitForTheNextPass()
    {
        var pending = new Queue<IpcMessage>([new NewTabCommand()]);
        ExperimentApp.DrainPendingCommands(pending, () => "default", _ => false, route =>
        {
            Assert.Equal("default", route.Desktop);
            Assert.False(route.ShouldSwitchDesktop(placementUnverified: false));
            Assert.Equal(new NewTabCommand(), route.NewTab);
            pending.Enqueue(new ActivateCommand());
        });
        Assert.IsType<ActivateCommand>(Assert.Single(pending));
    }
}
