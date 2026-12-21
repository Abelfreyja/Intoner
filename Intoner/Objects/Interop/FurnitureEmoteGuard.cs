using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Intoner.Logging;
using Intoner.Services.Interop;
using Microsoft.Extensions.Logging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Interop
{
    internal sealed unsafe class FurnitureEmoteGuard : FrameworkNativeService
    {
        [StructLayout(LayoutKind.Sequential, Size = 0x40)]
        private struct SnapResult
        {
            public Vector3 PrimaryPosition;
            public float PrimaryRotation;
            private fixed byte _padding0[12];
            public Vector3 FallbackPosition;
            public float FallbackRotation;
            private fixed byte _padding1[12];
            public nint LayoutInstance;
        }

        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool ResolveSnapDelegate(nint actor, SnapResult* result);

        private readonly ILogger<FurnitureEmoteGuard> _logger;
        private readonly IGameInteropProvider         _gameInteropProvider;

        private readonly nint _snapVariantZeroAddress;
        private readonly nint _snapVariantOneAddress;

        private readonly Lock _trackedInstancesLock = new();
        private readonly Dictionary<FurnitureNativeInstance, nint[]> _trackedInstanceGroups = [];
        private readonly Dictionary<nint, FurnitureNativeInstance> _trackedInstances = [];

        private Hook<EmoteManager.Delegates.ExecuteEmote>? _executeEmoteHook;
        private Hook<ResolveSnapDelegate>?  _snapVariantZeroHook;
        private Hook<ResolveSnapDelegate>?  _snapVariantOneHook;
        private int _available;

        public bool IsAvailable => !IsDisposing && Volatile.Read(ref _available) != 0;

        public FurnitureEmoteGuard(
            ILogger<FurnitureEmoteGuard> logger,
            IGameInteropProvider gameInteropProvider,
            ISigScanner sigScanner,
            IFramework framework)
            : base(framework, logger)
        {
            _logger              = logger;
            _gameInteropProvider = gameInteropProvider;

            _snapVariantZeroAddress = NativeAddressResolver.TryResolveJmpCallTarget(logger, sigScanner, IntonerSignatures.FurnitureSnapZero);
            _snapVariantOneAddress = NativeAddressResolver.TryResolveJmpCallTarget(logger, sigScanner, IntonerSignatures.FurnitureSnapOne);
        }

        protected override void InitializeCore()
        {
            try
            {
                _executeEmoteHook = Hooks.CreateRequired<EmoteManager.Delegates.ExecuteEmote>(
                    _gameInteropProvider, IntonerSignatures.FurnitureExecuteEmote.Address, ExecuteEmoteDetour, IntonerSignatures.FurnitureExecuteEmote.Label);
                _snapVariantZeroHook = Hooks.CreateRequired<ResolveSnapDelegate>(
                    _gameInteropProvider, _snapVariantZeroAddress, ResolveSnapVariantZeroDetour, IntonerSignatures.FurnitureSnapZero.Label);
                _snapVariantOneHook = Hooks.CreateRequired<ResolveSnapDelegate>(
                    _gameInteropProvider, _snapVariantOneAddress, ResolveSnapVariantOneDetour, IntonerSignatures.FurnitureSnapOne.Label);

                if (!Hooks.Enable())
                {
                    throw new InvalidOperationException("required furniture emote hooks are unavailable");
                }

                Volatile.Write(ref _available, 1);
            }
            catch (Exception ex)
            {
                Hooks.Dispose();
                _logger.LogWarning(ex, "furniture emote guard failed to initialize emote hooks");
            }
        }

        public void RegisterInstanceTree(FurnitureNativeInstance owner, IReadOnlyList<nint> instances)
        {
            lock (_trackedInstancesLock)
            {
                if (IsDisposing || owner.Instance == null)
                {
                    return;
                }

                RemoveTrackedGroup(owner);
                nint[] addresses = instances.ToArray();
                _trackedInstanceGroups.Add(owner, addresses);
                owner.EmoteTargetsDirty = false;
                foreach (nint address in addresses)
                {
                    _trackedInstances[address] = owner;
                }
            }
        }

        public void UnregisterInstanceTree(FurnitureNativeInstance owner)
        {
            lock (_trackedInstancesLock)
            {
                RemoveTrackedGroup(owner);
            }
        }

        public void ForgetInstance(nint address)
        {
            lock (_trackedInstancesLock)
            {
                if (_trackedInstances.Remove(address, out var owner))
                {
                    owner.EmoteTargetsDirty = true;
                }
            }
        }

        private bool ExecuteEmoteDetour(EmoteManager* emoteManager, ushort emoteId, EmoteController.PlayEmoteOption* playEmoteOption)
        {
            using InteropHookCollection.CallbackScope callback = Hooks.EnterCallback();

            if (_executeEmoteHook is null)
            {
                return false;
            }

            if (callback.IsActive && playEmoteOption != null && IsTrackedInstance((nint)playEmoteOption->Layout))
            {
                EmoteController.PlayEmoteOption sanitizedOption = *playEmoteOption;
                sanitizedOption.Layout = null;
                DiagnosticLog.Write(() => _logger.LogInformation(
                    "cleared helper furniture layout from play emote option for emote 0x{EmoteId:X}", emoteId));
                return _executeEmoteHook.OriginalDisposeSafe(emoteManager, emoteId, &sanitizedOption);
            }

            return _executeEmoteHook.OriginalDisposeSafe(emoteManager, emoteId, playEmoteOption);
        }

        private bool ResolveSnapVariantZeroDetour(nint actor, SnapResult* result)
            => ResolveSnapDetour(in _snapVariantZeroHook, actor, result);

        private bool ResolveSnapVariantOneDetour(nint actor, SnapResult* result)
            => ResolveSnapDetour(in _snapVariantOneHook, actor, result);

        private bool ResolveSnapDetour(in Hook<ResolveSnapDelegate>? hook, nint actor, SnapResult* result)
        {
            using InteropHookCollection.CallbackScope callback = Hooks.EnterCallback();

            if (hook is null)
            {
                return false;
            }

            bool resolved = hook.OriginalDisposeSafe(actor, result);

            if (!resolved || result == null || !callback.IsActive || !IsTrackedInstance(result->LayoutInstance))
            {
                return resolved;
            }

            nint layoutInstance = result->LayoutInstance;
            *result = default;
            DiagnosticLog.Write(() => _logger.LogInformation(
                "blocked emote snap onto helper furniture instance 0x{Address:X}", (ulong)layoutInstance));
            return false;
        }

        internal bool IsTrackedInstance(nint layoutInstance)
        {
            lock (_trackedInstancesLock)
            {
                return _trackedInstances.TryGetValue(layoutInstance, out var owner) && owner.Instance != null;
            }
        }

        private void RemoveTrackedGroup(FurnitureNativeInstance owner)
        {
            if (!_trackedInstanceGroups.Remove(owner, out nint[]? addresses))
            {
                return;
            }

            ICollection<KeyValuePair<nint, FurnitureNativeInstance>> registrations = _trackedInstances;
            foreach (nint address in addresses)
            {
                registrations.Remove(new(address, owner));
            }
        }

        protected override void DisposeCore()
        {
            Volatile.Write(ref _available, 0);
            base.DisposeCore();
            lock (_trackedInstancesLock)
            {
                _trackedInstanceGroups.Clear();
                _trackedInstances.Clear();
            }
        }
    }
}
