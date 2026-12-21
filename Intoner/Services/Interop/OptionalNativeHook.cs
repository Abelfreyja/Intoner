using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using Microsoft.Extensions.Logging;

namespace Intoner.Services.Interop;

internal sealed class OptionalNativeHook<T>(
    IGameInteropProvider interop,
    ISigScanner scanner,
    ILogger logger,
    NativeRelativeBranchTarget target,
    T detour) where T : Delegate
{
    internal InteropHookCollection Callbacks { get; } = new(logger);
    private Hook<T>? _hook;
    internal T Original => _hook!.OriginalDisposeSafe;
    internal bool Enabled => Callbacks.IsEnabled;

    internal void SetEnabled(bool enable)
    {
        if (enable != Enabled)
            Callbacks.SetOptionalEnabled(enable, target.Label, Register);
    }

    private void Register() => _hook = Callbacks.CreateRequired(interop, scanner, target, detour);
}
