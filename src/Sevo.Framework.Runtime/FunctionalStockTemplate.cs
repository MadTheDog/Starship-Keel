using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Mono.Cecil.Cil;
using UI.Codex;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    internal sealed class FunctionalStockTemplate
    {
        private static readonly ConditionalWeakTable<Brick,FunctionalStockTemplate> Bindings =
            new ConditionalWeakTable<Brick,FunctionalStockTemplate>();
        private static HashSet<string> receiverTemplateTypes = new HashSet<string>(StringComparer.Ordinal);

        private readonly Brick source;
        private readonly ResizeMode resizeMode;
        private readonly object[] recipe;
        private readonly ContentKind kind;
        private readonly Brick? stockRepeat;
        private readonly CompoundColliderDefinition? compoundCollider;
        private readonly BlockGridOptions? gridOptions;
        private readonly BlockPlacementGizmoOptions? placementGizmo;
        private PreparedAttachmentVisual? visual;
        private FunctionalStockTemplate? repeatTemplate;
        private Brick? ownedRepeat;
        private Bounds? modularBay;
        private BlockRepeatVisualOptions? blockRepeat;
        private int repeatAxis;
        internal static int BlockAxis(Brick? brick) =>
            brick!=null && Bindings.TryGetValue(brick,out var template) && template.blockRepeat!=null
                ? template.repeatAxis : -1;
        internal bool UsesModularSections => modularBay.HasValue;
        private bool HasBlockEnvelope => visual?.RenderEnvelope.HasValue == true && !visual.ShiftToEnvelopeCenter;
        private bool UsesCustomGeometry => kind is ContentKind.BlockRepeat or ContentKind.VisualPart || compoundCollider != null || gridOptions != null || HasBlockEnvelope;
        private Bounds RootBounds => compoundCollider?.ColliderBounds
            ?? (kind == ContentKind.VisualPart && visual?.RenderEnvelope is { } env ? env
            : HasBlockEnvelope ? source.VoxelCollider.bounds : source.boundsOverride);
        internal static bool IsVisualPart(Brick? brick) =>
            brick != null && Bindings.TryGetValue(brick, out var template) && template.kind == ContentKind.VisualPart;
        private StockRepeatUse RepeatUse => kind switch
        {
            ContentKind.AttachmentReceiver => StockRepeatUse.Receiver,
            ContentKind.ReceiverRepeat => StockRepeatUse.Segment,
            ContentKind.BlockRepeat => StockRepeatUse.BlockSection,
            _ when blockRepeat!=null => StockRepeatUse.BlockHost,
            _ => StockRepeatUse.None
        };

        private FunctionalStockTemplate(Brick source,ResizeMode resizeMode,object[] recipe,ContentKind kind,
            CompoundColliderDefinition? compoundCollider=null,BlockGridOptions? gridOptions=null,
            BlockPlacementGizmoOptions? placementGizmo=null)
        {
            this.source=source;
            this.resizeMode=resizeMode;
            this.recipe=recipe;
            this.kind=kind;
            this.compoundCollider=compoundCollider;
            this.gridOptions=gridOptions;
            this.placementGizmo=placementGizmo;
            if(kind==ContentKind.AttachmentReceiver) stockRepeat=StockTemplateResources.GetStockRepeat(source);
        }

        internal static bool DiscoverReceiverTemplates(ModuleDefinition module)
        {
            const string weaponType="VoxelEngine.SystemWeapon";
            receiverTemplateTypes=module.Types.Where(type=>!type.IsAbstract && type.Methods.Any(method=>
                method.Name=="OnInitialize" && method.HasBody && method.Body.Instructions.Any(instruction=>
                    instruction.OpCode.Code==Code.Call && instruction.Operand is MethodReference called
                    && called.DeclaringType.FullName==weaponType && called.Name=="SpawnSideAddon"
                    && called.HasThis && called.ReturnType.FullName=="System.Void" && called.Parameters.Count==1
                    && called.Parameters[0].ParameterType.FullName=="System.Boolean")))
                .Select(type=>type.FullName).ToHashSet(StringComparer.Ordinal);
            return receiverTemplateTypes.Count>0;
        }

        internal static bool TryPrepare(Brick? source,ContentKind kind,out FunctionalStockTemplate? template,out string reason,
            CompoundColliderDefinition? compoundCollider=null,BlockGridOptions? gridOptions=null,
            BlockPlacementGizmoOptions? placementGizmo=null)
        {
            template=null;
            if(source==null || source.brickID<0 || source.brickID>=Brick.BRICK_INDEX.Length
                || !ReferenceEquals(Brick.BRICK_INDEX[source.brickID],source))
            {
                reason="The selector did not return a registered native brick.";
                return false;
            }
            if((compoundCollider!=null || gridOptions!=null || placementGizmo!=null) && !Plugin.FunctionalBlockVisualsAvailable(out reason))
                return false;
            if(gridOptions != null)
            {
                int level = gridOptions.GridLevel ?? source.gridLevel;
                int min = gridOptions.MinGridSize ?? source.minGridSize;
                int max = gridOptions.MaxGridSize ?? source.maxGridSize;
                if(level < min || level > max)
                {
                    reason = "Combined template and declared grid bounds do not contain the requested level.";
                    return false;
                }
            }
            var type=source.GetType();
            bool stockCommand=type.IsGenericType && type.GetGenericTypeDefinition()==typeof(CommandBrick<>);
            bool staticCollider=type==typeof(Brick) || stockCommand && type.GetField("isDynDataCollider")?.GetValue(source) is false;
            if(kind==ContentKind.Attachment)
            {
                if(!IsSupportedAttachmentSource(source))
                {
                    reason="The template is not a native, nonstackable side attachment using local grid snapping.";
                    return false;
                }
                staticCollider=true;
            }
            bool receiver=kind==ContentKind.AttachmentReceiver;
            if(receiver && (!stockCommand || !receiverTemplateTypes.Contains(type.GetGenericArguments()[0].FullName ?? "")))
            {
                reason="The template does not declare the native side-slot layout.";
                return false;
            }
            if(!staticCollider || source.isConveyorBelt || source.isPipeSeeThrough || source.isFuelSeeThrough
                || source.minGridSize<0 || source.maxGridSize<source.minGridSize)
            {
                reason="The template requires an unsupported collider, transport, or grid contract.";
                return false;
            }
            var repeatUse=receiver ? StockRepeatUse.Receiver
                : kind==ContentKind.ReceiverRepeat ? StockRepeatUse.Segment : StockRepeatUse.None;
            if(!StockTemplateResources.IsTemplateAvailable(source,out reason,repeatUse)) return false;
            var (mode,args)=StockTemplateResources.CopyRecipe(source);
            if(gridOptions?.Resize is { } resizeOverride) mode=resizeOverride.ApplyTo(mode);
            if(!(mode.unit>0f) || float.IsInfinity(mode.unit) || source.VoxelMaterials.Any(material=>
                material.dynDataVert!=DynData_Vert.none || material.dynDataPixel!=DynData_Pixel.none))
            {
                reason="The template requires an unsupported resize or dynamic material contract.";
                return false;
            }
            if((receiver || kind is ContentKind.Attachment or ContentKind.ReceiverRepeat) && !SupportsAttachmentResize(mode,receiver))
            {
                reason="The receiver or attachment does not match the native side-slot resize rules.";
                return false;
            }
            if(kind==ContentKind.VisualPart) mode=new ResizeMode(mode.unit);
            template=new FunctionalStockTemplate(source,mode,args,kind,compoundCollider,gridOptions,placementGizmo);
            return true;
        }

        internal bool TryPrepareBlockRepeat(string key,BlockRepeatVisualOptions options,out string reason)
        {
            var max=resizeMode.maxScale;
            repeatAxis=BlockRepeatRendering.Axis(max.x,max.y,max.z);
            if(!resizeMode.canResize || repeatAxis<0 || resizeMode.linkMode!=ResizeMode.LinkMode.free
                || options.RepeatStart-options.RepeatEndOffset>Math.Max(max.x,Math.Max(max.y,max.z))
                || source.CollisionScaleFactor!=1f || resizeMode.unitStud<=0
                || Mathf.Abs(resizeMode.unitStud/32f-resizeMode.unit)>0.00001f)
            {
                reason="Block sections require one free resize axis (1..15), a reachable first section, full collision scale and a whole-stud step.";
                return false;
            }
            if(gridOptions?.IsDynamicGridSize ?? source.isDynamicGridSize)
            {
                int min=gridOptions?.MinGridSize ?? source.minGridSize;
                int upper=gridOptions?.MaxGridSize ?? source.maxGridSize;
                if(upper>byte.MaxValue || !BlockRepeatRendering.GridAligned(resizeMode.unitStud,min))
                {
                    reason="The repeat step must occupy whole studs at every declared grid level.";
                    return false;
                }
            }
            if(!Plugin.TryEnableBlockRepeats(out reason)) return false;
            var section=new FunctionalStockTemplate(source,new ResizeMode(resizeMode.unit), (object[])recipe.Clone(),
                ContentKind.BlockRepeat,gridOptions:gridOptions);
            section.visual=Plugin.PrepareBlockVisual(key,source,options.SelectRepeatVisual,compoundCollider?.ColliderBounds);
            if(section.visual==null)
            {
                reason="The block repeat requires a valid section visual.";
                return false;
            }
            blockRepeat=options;
            repeatTemplate=section;
            return true;
        }

        internal bool TryPrepareRepeat(string key,Func<WeaponAttachmentVisual?> selectVisual,bool modularSections,out string reason)
        {
            if(!Plugin.ReceiverRepeatsAvailable(out reason)) return false;
            if(stockRepeat==null)
            {
                reason="The selected receiver does not have a supported native repeat definition.";
                return false;
            }
            if(!TryPrepare(stockRepeat,ContentKind.ReceiverRepeat,out repeatTemplate,out reason)) return false;
            if(modularSections)
                PrepareModularSections(key,selectVisual);
            else
                repeatTemplate!.PrepareVisual(key,selectVisual);
            return true;
        }

        private void PrepareModularSections(string key,Func<WeaponAttachmentVisual?> selectVisual)
        {
            if(!TryGetSectionEnvelope(out var bay))
            {
                Plugin.ReportVisualFallback(key,"The template cannot render one grid-aligned repeat at every native section.");
                return;
            }
            if(!Plugin.TryEnableModularReceiverRendering(out var reason))
            {
                Plugin.ReportVisualFallback(key,reason);
                return;
            }
            var repeat=repeatTemplate!;
            repeat.PrepareVisual(key,selectVisual,bay);
            if(repeat.visual==null)
            {
                Plugin.ReportVisualFallback(key,"The modular layout needs a valid full-section mesh.");
                return;
            }
            modularBay=bay;
            repeat.modularBay=bay;
        }

        private bool TryGetSectionEnvelope(out Bounds bay)
        {
            bay=default;
            int unitStud=resizeMode.unitStud;
            if(stockRepeat==null || unitStud<=0 || source.repeatBrickStart!=0 || source.repeatBrickEndOffset!=0
                || source.VoxelMesh.renderData1.clusterCount<=0 || source.maxGridSize>byte.MaxValue)
                return false;
            var sectionOffset=new BrickInstanceData { gridPosition=new Vector3i(0,unitStud,0) };
            var localStep=sectionOffset.Position;
            if(localStep.x!=0f || localStep.z!=0f || !(localStep.y>0f) || float.IsInfinity(localStep.y))
                return false;
            var center=localStep*0.5f;
            for(int level=source.minGridSize;level<=source.maxGridSize;level++)
            {
                float scale=BrickInstanceData.GetGridSize(source,level);
                float step=scale*unitStud;
                int nativeStep=Mathf.RoundToInt(step);
                if(scale!=BrickInstanceData.GetGridSize(stockRepeat,level) || nativeStep<=0 || Mathf.Abs(nativeStep-step)>0.0001f)
                    return false;
                // The audited stock side-slot layout uses integer UnitGrid/2 along local Y.
                var socket=new BrickInstanceData
                {
                    brickId=checked((ushort)source.brickID),gridLevel=(byte)level,
                    gridPosition=new Vector3i(0,nativeStep/2,0)
                };
                if(socket.UnitGrid!=nativeStep || (nativeStep&1)!=0
                    || (socket.Position-center*scale).sqrMagnitude>1e-8f)
                    return false;
            }
            bay=new Bounds(center,Vector3.one*localStep.y);
            return true;
        }

        internal Brick CreateRepeat(int id,string displayName)
        {
            var repeat=repeatTemplate ?? throw new InvalidOperationException("The receiver repeat was not prepared.");
            var brick=new Brick(id,displayName,repeat.source.nameMesh,repeat.resizeMode,repeat.recipe)
            {
                isRepeatBrick=true
            };
            ownedRepeat=repeat.Complete(brick);
            return ownedRepeat;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool SupportsAttachmentResize(ResizeMode mode,bool receiver) => receiver
            ? mode.canResize && mode.vertical && mode.maxScale.x==0 && mode.maxScale.z==0
            : !mode.canResize;

        internal Brick Create(int id,string displayName,FunctionalBinding binding,CodexTab tab) => kind==ContentKind.AttachmentReceiver
            ? CreateReceiver(id,displayName,binding,tab)
            : LogicOutputProvider.UsesOutputs(binding.Key)
                ? CreateCommand<KeelLogicOutputCommand>(id,displayName,binding,tab)
                : CreateCommand<KeelFunctionalCommand>(id,displayName,binding,tab);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsSupportedAttachmentSource(Brick source)
        {
            const BindingFlags fields=BindingFlags.DeclaredOnly|BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            var type=source.GetType();
            return type==typeof(AddonBrick) && type.GetField("stackable",fields)?.GetValue(source) is false
                && Equals(type.GetField("addonType",fields)?.GetValue(source),AddonCommand.Type.weaponAddon) && source.forceLocalGrid;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private Brick CreateReceiver(int id,string displayName,FunctionalBinding binding,CodexTab tab)
            => CreateCommand<WeaponAttachmentReceiverCommand>(id,displayName,binding,tab);

        private sealed class StorageCommandBrick<T> : CommandBrick<T> where T : Command, new()
        {
            private readonly ItemStorageType storageType;

            public StorageCommandBrick(int id, string name, string nameMesh, ResizeMode resizeMode, object[] args, ItemStorageType storageType)
                : base(id, name, nameMesh, resizeMode, args)
            {
                this.storageType = storageType;
            }

            public override int GetItemStorageId(VoxelEntity entity, int instanceId)
            {
                if (entity?.Bricks == null || instanceId < 0 || instanceId >= entity.Bricks.brickIds.Length)
                    return 0;
                int commandId = entity.Bricks.brickIds[instanceId].commandId;
                return commandId > 0 && CommandManager.GetCommand(commandId) is IFunctionalCommand functional
                    ? functional.FunctionalState.StorageId
                    : 0;
            }

            public override ItemStorageType GetItemStorageType(VoxelEntity entity, int instanceId) => storageType;
        }

        private Brick CreateCommand<T>(int id,string displayName,FunctionalBinding binding,CodexTab tab) where T : Command,new()
        {
            CommandBrick<T> brick = binding.NativeStorageType is { } storageType
                ? new StorageCommandBrick<T>(id,displayName,source.nameMesh,resizeMode,recipe,storageType)
                : new CommandBrick<T>(id,displayName,source.nameMesh,resizeMode,recipe);
            brick.SetCommandArgs(new object[]{binding});
            brick.Tab(tab,false);
            return Complete(brick);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal Brick CreateAttachment(int id,string displayName,string key,CodexTab tab)
        {
            var brick=new ManagedWeaponAttachmentBrick(id,displayName,source.nameMesh,resizeMode,recipe,key);
            brick.Tab(tab,false);
            return Complete(brick);
        }

        internal Brick CreateOrdinaryBlock(int id,string displayName,CodexTab tab)
        {
            var brick=new Brick(id,displayName,source.nameMesh,resizeMode,recipe);
            brick.Tab(tab,false);
            return Complete(brick);
        }

        internal Brick CreateVisualPart(int id,string displayName)
        {
            var brick=new Brick(id,displayName,source.nameMesh,resizeMode,recipe);
            return Complete(brick);
        }

        private Brick Complete(Brick brick)
        {
            brick.colliderShape=compoundCollider?.RootShape(source.colliderShape) ?? source.colliderShape;
            brick.boundsOverride=RootBounds;
            brick.boundsCulling=kind==ContentKind.VisualPart ? RootBounds : (compoundCollider?.BoundsCulling ?? source.boundsCulling);
            if(compoundCollider!=null) brick.SubShapes=compoundCollider.ToNativeSubShapes();
            brick.CollisionWidth=source.CollisionWidth;
            brick.CollisionScaleFactor=source.CollisionScaleFactor;
            brick.isDynamicGridSize=kind==ContentKind.VisualPart ? false : (gridOptions?.IsDynamicGridSize ?? source.isDynamicGridSize);
            brick.gridLevel=kind==ContentKind.VisualPart ? 3 : (gridOptions?.GridLevel ?? source.gridLevel);
            brick.minGridSize=kind==ContentKind.VisualPart ? 3 : (gridOptions?.MinGridSize ?? source.minGridSize);
            brick.maxGridSize=kind==ContentKind.VisualPart ? 3 : (gridOptions?.MaxGridSize ?? source.maxGridSize);
            brick.gridLockOffset=source.gridLockOffset;
            brick.IsFacingForward=source.IsFacingForward;
            brick.NoMirroring=kind==ContentKind.Attachment || source.NoMirroring;
            brick.scaleUV=source.scaleUV;
            brick.massForUnitShape=source.massForUnitShape;
            brick.useMaterial=source.useMaterial;
            brick.canPaint=source.canPaint;
            brick.hasGlowPaint=source.hasGlowPaint;
            brick.defaultPaint=source.defaultPaint;
            brick.PreviewPaint=source.PreviewPaint;
            brick.GizmoDisplayForward=placementGizmo?.Forward ?? source.GizmoDisplayForward;
            brick.GizmoDisplayUp=placementGizmo?.Up ?? source.GizmoDisplayUp;
            brick.GizmoDisplayRight=placementGizmo?.Right ?? source.GizmoDisplayRight;
            brick.GizmoDisplayLeft=placementGizmo?.Left ?? source.GizmoDisplayLeft;
            if(kind==ContentKind.AttachmentReceiver) CopyReceiverRepeat(brick);
            if(blockRepeat!=null)
            {
                brick.repeatBrickId=checked((ushort)(ownedRepeat ?? throw new InvalidOperationException("Missing owned section.")).brickID);
                brick.repeatBrickStart=blockRepeat.RepeatStart;
                brick.repeatBrickEndOffset=blockRepeat.RepeatEndOffset;
            }
            Bindings.Add(brick,this);
            return brick;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void CopyReceiverRepeat(Brick brick)
        {
            if(repeatTemplate!=null && ownedRepeat==null)
                throw new InvalidOperationException("The receiver's repeat was not registered first.");
            brick.repeatBrickId=checked((ushort)(ownedRepeat?.brickID ?? stockRepeat?.brickID ?? 0));
            brick.repeatBrickStart=source.repeatBrickStart;
            brick.repeatBrickEndOffset=source.repeatBrickEndOffset;
        }

        internal static bool IsSupported(Brick brick,ContentKind kind)
        {
            return Bindings.TryGetValue(brick,out var template) && template.kind==kind
                && brick.IsCommand==(kind is ContentKind.Functional or ContentKind.AttachmentReceiver)
                && StockTemplateResources.IsSupported(brick,template.source,repeatUse:template.RepeatUse,
                    ownedRepeat:template.ownedRepeat,allowCustomGeometry:template.UsesCustomGeometry);
        }

        internal static bool TryLoad(Brick brick)
        {
            if(!Bindings.TryGetValue(brick,out var template)) return false;
            if(template.visual!=null)
                AttachmentVisualResources.Load(brick,template.source,template.visual,template.RepeatUse,template.ownedRepeat,
                    allowCustomCollider:template.UsesCustomGeometry);
            else StockTemplateResources.Load(brick,template.source,repeatUse:template.RepeatUse,ownedRepeat:template.ownedRepeat,
                allowCustomGeometry:template.UsesCustomGeometry);
            return true;
        }

        internal static bool MatchesDeclaredGeometry(Brick brick, Brick source, ResizeMode mode)
        {
            if (!Bindings.TryGetValue(brick,out var template) || !ReferenceEquals(source, template.source)) return false;
            var collider = template.compoundCollider;
            var grid = template.gridOptions;
            return mode.Equals(template.resizeMode)
                && brick.boundsOverride.Equals(template.RootBounds)
                && brick.boundsCulling.Equals(template.kind==ContentKind.VisualPart ? template.RootBounds : (collider?.BoundsCulling ?? source.boundsCulling))
                && brick.isDynamicGridSize == (template.kind==ContentKind.VisualPart ? false : (grid?.IsDynamicGridSize ?? source.isDynamicGridSize))
                && brick.gridLevel == (template.kind==ContentKind.VisualPart ? 3 : (grid?.GridLevel ?? source.gridLevel))
                && brick.minGridSize == (template.kind==ContentKind.VisualPart ? 3 : (grid?.MinGridSize ?? source.minGridSize))
                && brick.maxGridSize == (template.kind==ContentKind.VisualPart ? 3 : (grid?.MaxGridSize ?? source.maxGridSize))
                && (collider == null ? brick.SubShapes == null : collider.MatchesPrimitives(brick.SubShapes));
        }

        internal static CompoundColliderDefinition? ColliderFor(Brick brick) =>
            Bindings.TryGetValue(brick,out var template) ? template.compoundCollider : null;

        internal static Bounds? ExpectedColliderBounds(Brick brick) =>
            Bindings.TryGetValue(brick,out var template)
                ? template.compoundCollider?.ColliderBounds ?? (template.kind==ContentKind.VisualPart ? template.RootBounds : (Bounds?)null)
                : null;

        internal void PrepareVisual(string key,Func<WeaponAttachmentVisual?> selectVisual,Bounds? renderEnvelope=null)
            => visual=Plugin.PrepareAttachmentVisual(key,source,selectVisual,
                kind==ContentKind.ReceiverRepeat || kind==ContentKind.AttachmentReceiver && source.hasRepeatBrick,renderEnvelope);

        internal void PrepareBlockVisual(string key,Func<BlockVisualDefinition?> selectVisual)
            => visual=Plugin.PrepareBlockVisual(key,source,selectVisual,compoundCollider?.ColliderBounds);

        internal bool TryPrepareVisualPart(string key,Func<BlockVisualDefinition?> selectVisual,out string reason)
        {
            visual=Plugin.PrepareBlockVisual(key,source,selectVisual,null);
            if(visual==null)
            {
                reason="The visual part requires a valid custom visual definition.";
                return false;
            }
            reason="";
            return true;
        }

        internal static bool MatchesBlockRepeat(Brick brick,Brick? section) =>
            Bindings.TryGetValue(brick,out var template) && template.blockRepeat is { } options
            && section is { isRepeatBrick:true, hasRepeatBrick:false } && ReferenceEquals(section,template.ownedRepeat)
            && brick.repeatBrickId==section.brickID && ReferenceEquals(Brick.BRICK_INDEX[section.brickID],section)
            && brick.repeatEvenBrickId==0 && brick.repeatOddBrickId==0
            && brick.repeatBrickStart==options.RepeatStart && brick.repeatBrickEndOffset==options.RepeatEndOffset;

        internal static void VerifyRepeatBinding(Brick brick)
        {
            if(Bindings.TryGetValue(brick,out var block) && block.blockRepeat!=null && !MatchesBlockRepeat(brick,block.ownedRepeat))
                throw new InvalidOperationException("The managed block repeat binding changed: "+brick.brickID);
            if(Bindings.TryGetValue(brick,out var template) && template.kind==ContentKind.AttachmentReceiver
                && (!ReferenceEquals(StockTemplateResources.GetStockRepeat(template.source),template.stockRepeat)
                    || !StockTemplateResources.MatchesRepeat(brick,template.source,template.ownedRepeat)))
                throw new InvalidOperationException("The managed receiver's repeat binding changed: "+brick.brickID);
        }

        internal static bool IsReceiverRepeat(Brick host,int repeatId) =>
            Bindings.TryGetValue(host,out var template) && MatchesReceiverRepeat(host,repeatId,template);

        internal static bool ShouldUseRepeatRenderDefinition(Brick host,int repeatId) =>
            Bindings.TryGetValue(host,out var template) && (template.blockRepeat!=null
                ? repeatId==host.repeatBrickId && MatchesBlockRepeat(host,template.ownedRepeat)
                : (template.visual!=null || template.ownedRepeat!=null) && MatchesReceiverRepeat(host,repeatId,template));

        internal static bool TryGetModularReceiver(Brick host,out Brick repeat,out Bounds bay)
        {
            if(Bindings.TryGetValue(host,out var template) && template.kind==ContentKind.AttachmentReceiver
                && template.ownedRepeat is { } owned && template.modularBay is { } envelope
                && MatchesReceiverRepeat(host,owned.brickID,template))
            {
                repeat=owned;
                bay=envelope;
                return true;
            }
            repeat=null!;
            bay=default;
            return false;
        }

        internal static bool TryGetModularBay(Brick definition,out Bounds bay)
        {
            if(Bindings.TryGetValue(definition,out var template) && template.kind==ContentKind.ReceiverRepeat
                && template.modularBay is { } envelope)
            {
                bay=envelope;
                return true;
            }
            bay=default;
            return false;
        }

        internal static Brick? GetModularLegacyRepeat(BrickInstanceData data,BrickIds ids)
        {
            if(!data.IsValid || data.Brick?.isRepeatBrick!=true || ids.commandId<=0
                || CommandManager.GetCommand(ids.commandId) is not WeaponAttachmentReceiverCommand receiver)
                return null;
            var parent=receiver.brickData;
            return parent.Brick is { } host && TryGetModularReceiver(host,out var repeat,out _)
                && data.brickId!=repeat.brickID && ManagedWeaponAttachmentBrick.MatchesRepeatPlacement(parent,data) ? repeat : null;
        }

        private static bool MatchesReceiverRepeat(Brick host,int repeatId,FunctionalStockTemplate template) =>
            template.kind==ContentKind.AttachmentReceiver && repeatId>0 && repeatId<Brick.BRICK_INDEX.Length
            && host.repeatBrickId==(template.ownedRepeat?.brickID ?? template.stockRepeat?.brickID ?? 0)
            && (template.stockRepeat?.brickID==repeatId && ReferenceEquals(Brick.BRICK_INDEX[repeatId],template.stockRepeat)
                || template.ownedRepeat?.brickID==repeatId && ReferenceEquals(Brick.BRICK_INDEX[repeatId],template.ownedRepeat));
    }
}
