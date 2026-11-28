using Dalamud.Game.Command;
using Dalamud.Interface;
using Intoner.Services.Interop;
using Intoner.Utils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Intoner.Services;

internal sealed class IntonerPluginHost : IAsyncDisposable
{
    private readonly IntonerDalamudServices _dalamudServices;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Lock _sessionStateLock = new();

    private ServiceProvider? _provider;
    private IntonerSessionHost? _sessionHost;
    private CancellationTokenSource? _sessionStartup;
    private long _logoutGeneration;
    private long _sessionHostGeneration;
    private CancellationTokenSource? _lifecycleCts;
    private CancellationToken _lifecycleToken;
    private bool _loaded;
    private bool _commandRegistered;
    private bool _uiEventsRegistered;
    private bool _clientEventsRegistered;
    private volatile bool _disposed;

    public IntonerPluginHost(IntonerDalamudServices dalamudServices)
    {
        _dalamudServices = dalamudServices;
    }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loaded)
        {
            return;
        }

        try
        {
            ServiceCollection services = [];
            services.AddIntonerServices(_dalamudServices);
            _provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true,
            });

            await Task.Run(() => IntonerSignatures.Verify(_dalamudServices.SigScanner,
                _provider.GetRequiredService<ILogger<IntonerPluginHost>>()), cancellationToken).ConfigureAwait(false);
            await _provider.GetRequiredService<IntonerPluginRuntime>().StartAsync(cancellationToken).ConfigureAwait(false);

            _commandRegistered = _dalamudServices.CommandManager.AddHandler(IntonerCommand.Name, new CommandInfo(OnCommand)
            {
                HelpMessage = $"Toggle Intoner. Use {IntonerCommand.Name} help for more commands.",
            });

            if (!_commandRegistered)
            {
                throw new InvalidOperationException($"The {IntonerCommand.Name} command is already registered.");
            }

            IUiBuilder uiBuilder = _dalamudServices.PluginInterface.UiBuilder;
            uiBuilder.OpenConfigUi += HandleOpenConfigUiRequested;
            uiBuilder.OpenMainUi += RequestMainWindowToggle;
            _uiEventsRegistered = true;

            _lifecycleCts = new CancellationTokenSource();
            _lifecycleToken = _lifecycleCts.Token;
            _dalamudServices.ClientState.Login += HandleClientLogin;
            _dalamudServices.ClientState.Logout += HandleClientLogout;
            _clientEventsRegistered = true;
            _loaded = true;

            using CancellationTokenSource loadCts = CancellationTokenSource.CreateLinkedTokenSource(_lifecycleToken, cancellationToken);
            await UpdateSessionHostAsync(0, loadCts.Token).ConfigureAwait(false);
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sessionStateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        using CancellationTokenSource? lifecycleCts = _lifecycleCts;
        if (lifecycleCts is not null)
        {
            await lifecycleCts.CancelAsync().ConfigureAwait(false);
        }

        if (_clientEventsRegistered)
        {
            _dalamudServices.ClientState.Login -= HandleClientLogin;
            _dalamudServices.ClientState.Logout -= HandleClientLogout;
        }

        if (_uiEventsRegistered)
        {
            IUiBuilder uiBuilder = _dalamudServices.PluginInterface.UiBuilder;
            uiBuilder.OpenConfigUi -= HandleOpenConfigUiRequested;
            uiBuilder.OpenMainUi -= RequestMainWindowToggle;
        }

        if (_commandRegistered)
        {
            _dalamudServices.CommandManager.RemoveHandler(IntonerCommand.Name);
        }

        await _lifecycleLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await DisposeServicesAsync(TakeSessionHost(), _provider).ConfigureAwait(false);
        }
        finally
        {
            _provider = null;
            _lifecycleLock.Release();
        }
    }

    internal static async ValueTask DisposeServicesAsync(IAsyncDisposable? session, ServiceProvider? provider)
    {
        try
        {
            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (provider is not null)
            {
                await provider.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private bool IsGameSessionActive
        => !_disposed && _dalamudServices.ClientState.IsLoggedIn;

    private bool IsCurrentSession(long generation)
        => generation == Volatile.Read(ref _logoutGeneration) && IsGameSessionActive;

    private async Task UpdateSessionHostAsync(long generation, CancellationToken cancellationToken, bool startSession = true)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_sessionHost is not null && _sessionHostGeneration < generation)
            {
                await DisposeServicesAsync(TakeSessionHost(), null).ConfigureAwait(false);
            }

            if (!startSession || _sessionHost is not null)
            {
                return;
            }

            using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (_sessionStateLock)
            {
                if (!IsCurrentSession(generation))
                {
                    return;
                }

                _sessionStartup = startup;
            }

            try
            {
                await StartSessionAsync(generation, startup.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (startup.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // logout cancelled this session while the plugin stays loaded
            }
            finally
            {
                lock (_sessionStateLock)
                {
                    _sessionStartup = null;
                }
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StartSessionAsync(long generation, CancellationToken cancellationToken)
    {
        IntonerSessionHost host = await IntonerSessionHost.PrepareAsync(_provider!, cancellationToken).ConfigureAwait(false);
        try
        {
            await FrameworkThreadUtility.RunOnTickAsync(_dalamudServices.Framework,
                () => ActivateSession(host, generation, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (!ReferenceEquals(_sessionHost, host))
            {
                await host.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private void ActivateSession(IntonerSessionHost host, long generation, CancellationToken cancellationToken)
    {
        lock (_sessionStateLock)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsCurrentSession(generation) || _dalamudServices.Framework.IsFrameworkUnloading)
            {
                return;
            }

            host.Session.Start();
            _sessionHostGeneration = generation;
            _sessionHost = host;
        }
    }

    private IntonerSessionHost? TakeSessionHost()
    {
        IntonerSessionHost? host = _sessionHost;
        _sessionHost = null;
        return host;
    }

    private void HandleClientLogin()
    {
        long generation = Volatile.Read(ref _logoutGeneration);
        RunLifecycleTask(() => UpdateSessionHostAsync(generation, _lifecycleToken));
    }

    private void HandleClientLogout(int type, int code)
    {
        _ = type;
        _ = code;

        long generation;
        lock (_sessionStateLock)
        {
            generation = Interlocked.Increment(ref _logoutGeneration);
            _sessionStartup?.Cancel();
        }

        RunLifecycleTask(() => UpdateSessionHostAsync(generation, CancellationToken.None, startSession: false));
    }

    internal void RunLifecycleTask(Func<Task> taskFactory)
    {
        if (_disposed)
        {
            return;
        }

        _ = Task.Run(() => RunLifecycleTaskAsync(taskFactory), CancellationToken.None);
    }

    private async Task RunLifecycleTaskAsync(Func<Task> taskFactory)
    {
        try
        {
            await taskFactory().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // shutdown cancels pending session startup
        }
        catch (Exception ex)
        {
            _dalamudServices.Log.Error(ex, "Intoner session lifecycle failed");
        }
    }

    private void OnCommand(string command, string args)
    {
        if (_disposed)
        {
            return;
        }

        if (!IntonerCommand.TryParse(args, out IntonerCommand request, out string error))
        {
            _dalamudServices.ChatGui.PrintIntonerError(error);
            return;
        }

        if (request.Kind == IntonerCommandKind.Help)
        {
            _dalamudServices.ChatGui.PrintIntoner(IntonerChat.Help(request.Argument));
            return;
        }

        _ = ExecuteCommandAsync(request);
    }

    private async Task ExecuteCommandAsync(IntonerCommand command)
    {
        IntonerSessionHost? session = _sessionHost;

        try
        {
            await FrameworkThreadUtility.RunOnTickAsync(_dalamudServices.Framework,
                () => ExecuteSessionCommand(command, session), _lifecycleToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_lifecycleToken.IsCancellationRequested || _dalamudServices.Framework.IsFrameworkUnloading)
        {
            // shutdown cancels queued commands
        }
        catch (Exception ex)
        {
            _dalamudServices.Log.Error(ex, "Intoner command failed");
            _dalamudServices.ChatGui.PrintIntonerError("The command failed. Check the log for details.");
        }
    }

    private void ExecuteSessionCommand(IntonerCommand command, IntonerSessionHost? session)
    {
        if (_disposed || !_dalamudServices.Framework.IsInFrameworkUpdateThread || _dalamudServices.Framework.IsFrameworkUnloading)
        {
            return;
        }

        if (!_lifecycleLock.Wait(0, CancellationToken.None))
        {
            _dalamudServices.ChatGui.PrintIntonerError("Intoner is starting or stopping. Try again when it is ready.");
            return;
        }

        try
        {
            if (!IsCurrentSession(_sessionHostGeneration) || session is null || !ReferenceEquals(_sessionHost, session))
            {
                _dalamudServices.ChatGui.PrintIntonerError("Intoner is not ready. Log in and wait for it to finish loading.");
                return;
            }

            session.ExecuteCommand(command);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void HandleOpenConfigUiRequested()
    {
        if (IsGameSessionActive && _sessionHost is not null)
        {
            _ = ExecuteCommandAsync(new(IntonerCommandKind.Settings));
        }
    }

    private void RequestMainWindowToggle()
    {
        if (IsGameSessionActive && _sessionHost is not null)
        {
            _ = ExecuteCommandAsync(new(IntonerCommandKind.WindowToggle));
        }
    }
}
