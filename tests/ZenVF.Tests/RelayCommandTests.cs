using ZenVF.Models;
using ZenVF.Services;
using ZenVF.ViewModels;

namespace ZenVF.Tests;

public class RelayCommandTests
{
    [Fact]
    public async Task AsyncRelayCommandRoutesExceptionsToErrorHandler()
    {
        Exception? captured = null;
        TaskCompletionSource done = new();
        AsyncRelayCommand command = new(
            async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("boom");
            },
            onError: ex =>
            {
                captured = ex;
                done.TrySetResult();
            });

        command.Execute(null);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.IsType<InvalidOperationException>(captured);
        Assert.Equal("boom", captured!.Message);
    }

    [Fact]
    public void MainViewModelLogDoesNotThrowWithoutWpfApplication()
    {
        using MainViewModel vm = new(new AppOptions { Demo = true });
        vm.Log(LogLevel.Info, "test log without Application.Current");

        Assert.Contains(vm.LogItems, entry => entry.Message == "test log without Application.Current");
    }
}
