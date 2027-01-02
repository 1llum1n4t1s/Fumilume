using Fumilume.Services;

namespace Fumilume.Tests;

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
    public async Task ADeniedConnectionReportsFailureInsteadOfThrowing()
    {
        using var storage = new TemporaryStorage();
        var instanceName = NewInstanceName();
        using var first = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        using var second = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        second.Connect = (_, _, _) => throw new UnauthorizedAccessException("denied");

        var forwarded = await second.ForwardArgumentsAsync(["a.txt"], TestContext.Current.CancellationToken);

        Assert.False(forwarded);
    }

    [Fact]
    public async Task APipeThatCannotBeCreatedNeitherBlocksStartupNorSpins()
    {
        using var storage = new TemporaryStorage();
        var attempts = 0;
        var instance = SingleInstanceCoordinator.Create(NewInstanceName(), storage.Path, _ =>
        {
            if (Interlocked.Increment(ref attempts) > 1000)
            {
                Thread.Sleep(Timeout.Infinite);
            }

            throw new IOException("busy");
        });

        await Task.Delay(500, TestContext.Current.CancellationToken);
        instance.Dispose();
        await instance.Listening.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.InRange(Volatile.Read(ref attempts), 1, 100);
    }

    [Fact]
    public async Task StoppingMakesSendersFailAndResumingAcceptsThemAgain()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var storage = new TemporaryStorage();
        var instanceName = NewInstanceName();
        using var first = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        using var second = SingleInstanceCoordinator.Create(instanceName, storage.Path);
        var received = new System.Collections.Concurrent.ConcurrentQueue<string>();
        first.SetArgumentsHandler(arguments => received.Enqueue(arguments[0]));

        await first.StopAcceptingAsync();
        var whileStopped = await second.ForwardArgumentsAsync(["lost.txt"], cancellationToken, 300);
        first.ResumeAccepting();
        var afterResume = await second.ForwardArgumentsAsync(["kept.txt"], cancellationToken);
        for (var attempt = 0; attempt < 100 && received.IsEmpty; attempt++)
        {
            await Task.Delay(50, cancellationToken);
        }

        Assert.False(whileStopped);
        Assert.True(afterResume);
        Assert.Equal(["kept.txt"], received);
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
}
