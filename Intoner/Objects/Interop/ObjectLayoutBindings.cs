using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using Intoner.Services.Interop;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;

namespace Intoner.Objects.Interop
{
    [SuppressMessage("Security", "S6640", Justification = "layout bindings require typed unmanaged pointers")]
    internal sealed unsafe class ObjectLayoutBindings
    {
        public readonly nint LayoutInstanceInit;
        public readonly nint SoundLoadResources;
        public readonly delegate* unmanaged<SharedGroupLayoutInstance*, uint, ushort, byte> SetMaterial;

        public nint[] PrimaryCreators { get; } = [];
        public nint SecondaryCreator { get; }
        public nint[] Deinitializers { get; } = [];
        public nint[] ActivitySetters { get; } = [];
        public bool IsAvailable { get; }

        public ObjectLayoutBindings(ILogger<ObjectLayoutBindings> logger, ISigScanner scanner)
        {
            SetMaterial = (delegate* unmanaged<SharedGroupLayoutInstance*, uint, ushort, byte>)NativeAddressResolver.TryResolveJmpCallTarget(
                logger, scanner, IntonerSignatures.SharedGroupLayoutInstanceSetMaterial);
            SoundLoadResources = NativeAddressResolver.TryResolveJmpCallTarget(logger, scanner, IntonerSignatures.SoundLayoutInstanceLoadResources);
            ILayoutInstance.ILayoutInstanceVirtualTable* bgParts = ResolveVirtualTable(IntonerSignatures.BgPartsLayoutInstanceVirtualTable);
            ILayoutInstance.ILayoutInstanceVirtualTable* vfx = ResolveVirtualTable(IntonerSignatures.VfxLayoutInstanceVirtualTable);
            ILayoutInstance.ILayoutInstanceVirtualTable* sound = ResolveVirtualTable(IntonerSignatures.SoundLayoutInstanceVirtualTable);
            ILayoutInstance.ILayoutInstanceVirtualTable* envLocation = ResolveVirtualTable(IntonerSignatures.EnvLocationLayoutInstanceVirtualTable);
            ILayoutInstance.ILayoutInstanceVirtualTable* sharedGroup = ResolveVirtualTable(IntonerSignatures.SharedGroupLayoutInstanceVirtualTable);
            ILayoutInstance.ILayoutInstanceVirtualTable* triggerBox = ResolveVirtualTable(IntonerSignatures.TriggerBoxLayoutInstanceVirtualTable);
            ILayoutInstance.ILayoutInstanceVirtualTable* collisionBox = ResolveVirtualTable(IntonerSignatures.CollisionBoxLayoutInstanceVirtualTable);
            ILayoutInstance.ILayoutInstanceVirtualTable* housingObject = ResolveVirtualTable(IntonerSignatures.HousingObjectLayoutInstanceVirtualTable);
            ILayoutInstance.ILayoutInstanceVirtualTable* waterRange = ResolveVirtualTable(IntonerSignatures.WaterRangeLayoutInstanceVirtualTable);
            ILayoutInstance.ILayoutInstanceVirtualTable* mapRange = ResolveVirtualTable(IntonerSignatures.MapRangeLayoutInstanceVirtualTable);
            ReadOnlySpan<nint> required =
            [
                (nint)bgParts, (nint)sharedGroup, (nint)triggerBox, (nint)collisionBox,
                (nint)housingObject, (nint)waterRange, (nint)mapRange, (nint)vfx, (nint)envLocation, (nint)sound,
            ];
            IsAvailable = !required.Contains(0);

            if (IsAvailable)
            {
                LayoutInstanceInit = (nint)bgParts->Init;
                PrimaryCreators = new[] { (nint)triggerBox->CreatePrimary, (nint)collisionBox->CreatePrimary, (nint)housingObject->CreatePrimary, (nint)vfx->CreatePrimary }.Distinct().ToArray();
                SecondaryCreator = (nint)bgParts->CreateSecondary;
                Deinitializers = new[]
                {
                    (nint)bgParts->Deinit, (nint)sharedGroup->Deinit, (nint)triggerBox->Deinit,
                    (nint)collisionBox->Deinit, (nint)housingObject->Deinit, (nint)waterRange->Deinit,
                    (nint)mapRange->Deinit, (nint)vfx->Deinit, (nint)envLocation->Deinit, (nint)sound->Deinit,
                }.Distinct().ToArray();
                ActivitySetters = new[] { (nint)bgParts->SetActive, (nint)vfx->SetActive, (nint)envLocation->SetActive }.Distinct().ToArray();
                IsAvailable = LayoutInstanceInit != 0 && SecondaryCreator != 0 && !PrimaryCreators.Contains(0) && !Deinitializers.Contains(0) && !ActivitySetters.Contains(0);
            }

            ILayoutInstance.ILayoutInstanceVirtualTable* ResolveVirtualTable(NativeStaticAddressTarget target)
                => NativeAddressResolver.ReadVirtualTable(scanner,
                    (ILayoutInstance.ILayoutInstanceVirtualTable*)NativeAddressResolver.TryResolveStaticAddress(logger, scanner, target));
        }
    }
}
