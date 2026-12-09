using Fumilume.Services;

namespace Fumilume.Tests;

/// <summary>SingleInstanceCoordinator。ロックファイルと名前付きパイプは、テストごとに固有の名前と一時フォルダーで分ける。</summary>
public sealed class SingleInstanceCoordinatorTests
{
    private static string NewInstanceName() => $"test-{Guid.NewGuid():N}";

    [Fact]
    public async Task ASecondInstanceForwardsItsArgumentsToTheFirstInstance()
    {
        using var storage = new TemporaryStorage();
        var instanceName = NewInstanceName();
        using var first = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        using var second = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        var received = new TaskCompletionSource<IReadOnlyList<string>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var forwarded = await second.ForwardArgumentsAsync(
            [@"C:\docs\one.md", @"C:\docs\日本語.txt"],
            TestContext.Current.CancellationToken);
        first.SetArgumentsHandler(arguments => received.TrySetResult(arguments));

        Assert.True(first.IsPrimary);
        Assert.False(second.IsPrimary);
        Assert.True(forwarded);
        Assert.Equal(
            [@"C:\docs\one.md", @"C:\docs\日本語.txt"],
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ArgumentsForwardedAfterTheHandlerIsSetAreDeliveredToIt()
    {
        using var storage = new TemporaryStorage();
        var instanceName = NewInstanceName();
        using var first = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        using var second = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        var received = new TaskCompletionSource<IReadOnlyList<string>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        first.SetArgumentsHandler(arguments => received.TrySetResult(arguments));

        await second.ForwardArgumentsAsync([@"C:\docs\late.md"], TestContext.Current.CancellationToken);

        Assert.Equal(
            [@"C:\docs\late.md"],
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SeveralForwardsAreDeliveredInTheOrderTheyWereSent()
    {
        using var storage = new TemporaryStorage();
        var instanceName = NewInstanceName();
        using var first = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        using var second = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        var batches = new List<IReadOnlyList<string>>();
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.SetArgumentsHandler(arguments =>
        {
            lock (batches)
            {
                batches.Add(arguments);
                if (batches.Count == 2)
                {
                    both.TrySetResult();
                }
            }
        });

        await second.ForwardArgumentsAsync([@"C:\docs\one.md"], TestContext.Current.CancellationToken);
        await second.ForwardArgumentsAsync([@"C:\docs\two.md"], TestContext.Current.CancellationToken);
        await both.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal([[@"C:\docs\one.md"], [@"C:\docs\two.md"]], batches);
    }

    [Fact]
    public async Task ThePrimaryInstanceHasNobodyToForwardTo()
    {
        using var storage = new TemporaryStorage();
        using var primary = SingleInstanceCoordinator.Create(NewInstanceName(), storage.Path);

        var forwarded = await primary.ForwardArgumentsAsync(
            [@"C:\docs\one.md"],
            TestContext.Current.CancellationToken);

        Assert.False(forwarded);
    }

    [Fact]
    public async Task ForwardingFailsWhenTheFirstInstanceIsGone()
    {
        using var storage = new TemporaryStorage();
        var instanceName = NewInstanceName();
        var first = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        using var second = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        first.Dispose();

        var forwarded = await second.ForwardArgumentsAsync(
            [@"C:\docs\one.md"],
            TestContext.Current.CancellationToken,
            connectionTimeoutMilliseconds: 20);

        Assert.False(forwarded);
    }

    [Fact]
    public void ANewInstanceBecomesPrimaryOnceTheFirstOneIsDisposed()
    {
        using var storage = new TemporaryStorage();
        var instanceName = NewInstanceName();
        var first = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        first.Dispose();

        using var next = SingleInstanceCoordinator.Create(instanceName, storage.Path);

        Assert.True(next.IsPrimary);
    }

    [Fact]
    public void DisposingTwiceIsHarmless()
    {
        using var storage = new TemporaryStorage();
        var instance = SingleInstanceCoordinator.Create(NewInstanceName(), storage.Path);
        instance.Dispose();

        var exception = Record.Exception(instance.Dispose);

        Assert.Null(exception);
    }

    [Fact]
    public void ARegisteredHandlerMustNotBeNull()
    {
        using var storage = new TemporaryStorage();
        using var instance = SingleInstanceCoordinator.Create(NewInstanceName(), storage.Path);

        Assert.Throws<ArgumentNullException>(() => instance.SetArgumentsHandler(null!));
    }
}
