using Mono.Cecil;
using Mono.Cecil.Cil;
using Sevo.Framework.Runtime;
using UnityEngine;
using VoxelEngine;
using Atlas = Sevo.Framework.Runtime.AttachmentMaterialResources;
using Sections = Sevo.Framework.Runtime.BlockRepeatRendering;

internal static class BlockSurfaceTests
{
    internal static int Run(ModuleDefinition module)
    {
        int checks=0;
        void Check(bool condition,string message)
        {
            if(!condition) throw new Exception("Block surfaces: "+message);
            checks++;
        }
        void Reject<T>(Action action) where T:Exception
        {
            try { action(); }
            catch(T) { checks++; return; }
            throw new Exception("Expected "+typeof(T).Name);
        }

        var color=new Color32(10,20,30,77);
        var original=new VoxelVisualMaterial(0,color,true,173);
        var surface=original.WithSurface(91,202);
        Check(original.Metallic==0 && original.Smoothness==0 && original.SurfaceMap is null,"legacy surface defaults");
        Check(Atlas.Pack(original,false,71,null).Equals(new Color32(0,0,0,173)),"unpainted legacy packing");
        Check(Atlas.Pack(surface,true,71,null).Equals(new Color32(91,202,255,173)),"surface constants and preserved paint");
        Check(Atlas.Pack(surface,false,0,new Color32(13,54,255,0)).Equals(new Color32(13,54,0,173)),"only map RG consumed");
        Check(Atlas.EmissionByte(173,true,71)==48 && Atlas.EmissionByte(255,true,0)==0
            && Atlas.EmissionByte(173,false,0)==173,"masked emission rounding and defaults");
        Check(surface.Color.Equals(color) && surface.Paintable && surface.FallbackMaterialSlot==0,"immutable copy");
        Reject<ArgumentNullException>(()=>surface.WithSurfaceMap(null!));

        Atlas.SurfaceKey Key(VoxelVisualMaterial material,bool paint=true,VoxelMaterial template=default,
            Color32[]? pixels=null,Color32[]? map=null) =>
            new(Atlas.CreateRow(template,material,paint && material.Paintable),material,pixels,map);
        Check(Key(original).Equals(Key(new VoxelVisualMaterial(1,color,true,173),template:new VoxelMaterial{Id=22,TextureID=34})),
            "equivalent normalized stock rows");
        Check(!Key(original).Equals(Key(surface)) && !Key(surface).Equals(Key(surface.WithSurface(91,201))),"both constants matter");
        Check(!Key(original).Equals(Key(original,false)) &&
            Key(original,false).Equals(Key(new VoxelVisualMaterial(0,color,false,173))),"effective paint state");
        Check(!Key(original).Equals(Key(new VoxelVisualMaterial(0,color,true,172))),"emission strength");
        Check(!Key(original).Equals(Key(original,template:new VoxelMaterial{sizeUnit=2})) &&
            !Key(original).Equals(Key(original,template:new VoxelMaterial{thresholdGeoHigh=0.9f})),"inherited template properties");
        var a=Key(original,pixels:new[]{color},map:new[]{new Color32(1,2,0,0)});
        Check(a.Equals(Key(original,pixels:new[]{color},map:new[]{new Color32(1,2,99,72)})),"readable content, irrelevant map BA");
        Check(!a.Equals(Key(original,pixels:new[]{color},map:new[]{new Color32(1,3,0,0)})),"surface map content");
        Check(!a.Equals(Key(original,pixels:new[]{default(Color32)},map:new[]{new Color32(1,2,0,0)})),"albedo content");

        var pool=new Dictionary<Atlas.SurfaceKey,VoxelMaterial>();
        VoxelMaterial Resolve(int index)
        {
            var key=Key(new VoxelVisualMaterial(0,new Color32((byte)index,0,0,255)));
            if(!pool.TryGetValue(key,out var row))
                pool.Add(key,row=new VoxelMaterial { Id=1024+pool.Count,TextureID=200+pool.Count,specularID=150+pool.Count });
            return row;
        }
        var compact=Atlas.Compact(21,new[]{20,4,20,1,4},i=>Resolve(i==1?20:i),out var slots);
        Check(compact.Length==2 && pool.Count==2 && slots[20]==0 && slots[4]==1 && slots[1]==0 && slots[0]==-1,
            "sparse slots and duplicate definitions compact to dense local indices");
        Reject<InvalidOperationException>(()=>Atlas.Compact(2,new[]{2},Resolve,out _));
        for(int block=0;block<75;block++)
        {
            var order=Enumerable.Range(0,21).Select(x=>(x+block)%21).ToArray();
            var rows=Atlas.Compact(21,order,Resolve,out var local);
            Check(rows.Length==21 && order.All(i=>rows[local[i]].Equals(Resolve(i))),"shared rows across reordered palettes");
        }
        Check(pool.Count==21 && pool.Values.Select(row=>row.specularID).Distinct().Count()==21,"75 blocks share 21 pairs");
        var owned=pool.Values.ToDictionary(row=>row.Id);
        var live=new VoxelMaterial[1024+owned.Count];
        foreach(var row in owned.Values) live[row.Id]=row;
        byte[] Read(int slice,int mip) => new[]{(byte)slice,(byte)mip};
        byte[][] Mips(int slice) => Enumerable.Range(0,9).Select(mip=>Read(slice,mip)).ToArray();
        var snapshot=new MaterialBindingSnapshot<VoxelMaterial>(owned,
            owned.Values.ToDictionary(row=>row.TextureID,row=>Mips(row.TextureID)),
            owned.Values.ToDictionary(row=>row.specularID,row=>Mips(row.specularID)));
        Check(snapshot.Mismatch(live,Read,Read)==null,"shared binding snapshot");
        var last=owned.Values.Last();
        live[last.Id].TextureID++;
        Check(snapshot.Mismatch(live,Read,Read)!=null,"shared row mutation");
        live[last.Id]=last;
        Check(snapshot.Mismatch(live,(slice,mip)=>slice==last.TextureID && mip==8 ? Array.Empty<byte>() : Read(slice,mip),Read)!=null,
            "last diffuse mip mutation");
        Check(snapshot.Mismatch(live,Read,(slice,mip)=>slice==last.specularID && mip==8 ? Array.Empty<byte>() : Read(slice,mip))!=null,
            "last specular mip mutation");
        Check(Atlas.Capacity(2048,128,64)==256 && Atlas.Capacity(2048,2010,2020)==28
            && Atlas.Capacity(512,513,32)==0,"device cap and asymmetric atlas depths");

        bool Budget(bool block,int vertices,int triangles) => AttachmentVisualResources.WithinBudget(block,vertices,(uint)triangles*3);
        Check(Budget(true,16384,8192) && Budget(true,12000,6600),"block maximum and multi-meter mesh");
        Check(!Budget(true,16385,8192) && !Budget(true,16384,8193),"block overflow");
        Check(Budget(false,4096,2048) && !Budget(false,4097,2048) && !Budget(false,4096,2049),"weapon maximum");
        Check(!Budget(true,2,1) && !AttachmentVisualResources.WithinBudget(true,3,4),"malformed geometry");

        var options=new BlockRepeatVisualOptions("section",()=>null);
        Check(options.RepeatStart==1 && options.RepeatEndOffset==0 && new FunctionalBlockOptions().RepeatVisual==null,"opt-in only");
        Check(new FunctionalBlockOptions().PlacementGizmo==null,"placement gizmo opt-in only");
        var gizmo=new BlockPlacementGizmoOptions(forward:true,left:true);
        Check(gizmo.Forward && !gizmo.Up && !gizmo.Right && gizmo.Left,"placement gizmo flags");
        using var itemRt=ModuleDefinition.ReadModule(typeof(ItemDefinition).Assembly.Location);
        var itemDefType=itemRt.GetType("Sevo.Framework.Runtime.ItemDefinition");
        Check(itemDefType.Methods.Any(m=>m.IsConstructor && m.IsPublic && m.Parameters.Count==7),
            "existing 7-arg contextual ItemDefinition constructor preserved");
        Check(itemDefType.Methods.Any(m=>m.IsConstructor && m.IsPublic && m.Parameters.Count==8
            && m.Parameters.Last().ParameterType.Name=="ItemVisualDefinition"),
            "new 8-arg contextual ItemDefinition constructor accepts ItemVisualDefinition");
        Check(Enum.IsDefined(typeof(ItemSurfaceMode), ItemSurfaceMode.TintedSmooth),
            "smooth metallic ItemSurfaceMode.TintedSmooth available");
        Check(Enum.IsDefined(typeof(ItemSurfaceMode), ItemSurfaceMode.CustomMaterials),
            "multi-material ItemSurfaceMode.CustomMaterials available");
        var customItemMat = new ItemVisualMaterial(new Color32(180, 90, 40, 120), metallic: 210, smoothness: 190, emission: 0);
        Check(customItemMat.Color.Equals(new Color32(180, 90, 40, 255)) && customItemMat.Metallic == 210 && customItemMat.Smoothness == 190 && customItemMat.NormalMap == null,
            "ItemVisualMaterial immutable defaults and flat normal");
        Reject<ArgumentNullException>(() => new ItemVisualMaterial((Texture2D)null!));
        var customItemAudit = ContractAudit.EvaluateCustomItemMaterials(module);
        Check(customItemAudit.Available, customItemAudit.Reason);
        var customConnOpts = new CustomStorageConnectorOptions(
            new[]
            {
                new StorageAttachmentPoint { point = Vector3.zero, normal = -Vector3.up },
                new StorageAttachmentPoint { point = Vector3.up, normal = Vector3.up },
                new StorageAttachmentPoint { point = new Vector3(-0.5f, 0.5f, 0f), normal = -Vector3.right }
            },
            () => null) { DynamicGridSize = true, AddToTemplateMultiShapes = true };
        Check(customConnOpts.Ports.Count == 3 && customConnOpts.DynamicGridSize && customConnOpts.AddToTemplateMultiShapes,
            "CustomStorageConnectorOptions multi-port validation");
        var templateConnOpts = new CustomStorageConnectorOptions(
            new[]
            {
                new StorageAttachmentPoint { point = Vector3.zero, normal = -Vector3.up },
                new StorageAttachmentPoint { point = Vector3.up, normal = Vector3.up }
            })
        {
            PreserveTemplateResizeMode = true,
            DefaultPaint = new Color32(55, 165, 225, 255),
            PreviewPaint = new Color32(55, 165, 225, 255),
            SelectTemplateMesh = () => null
        };
        Check(templateConnOpts.SelectVisual == null && templateConnOpts.SelectTemplateMesh != null
            && templateConnOpts.PreserveTemplateResizeMode && templateConnOpts.DefaultPaint.HasValue
            && templateConnOpts.PreviewPaint.HasValue,
            "CustomStorageConnectorOptions stock-template mesh and paint options");
        Reject<ArgumentOutOfRangeException>(() => new CustomStorageConnectorOptions(Array.Empty<StorageAttachmentPoint>(), () => null));
        Reject<ArgumentException>(() => new CustomStorageConnectorOptions(new[] { new StorageAttachmentPoint { point = Vector3.zero, normal = Vector3.zero } }, () => null));
        Reject<ArgumentOutOfRangeException>(() => new CustomStorageConnectorOptions(Array.Empty<StorageAttachmentPoint>()));
        var tintAudit=ContractAudit.EvaluateTintedItemSurface(module);
        Check(tintAudit.Available,tintAudit.Reason);
        var tintMvid=module.Mvid;
        try
        {
            module.Mvid=Guid.NewGuid();
            Check(ContractAudit.EvaluateTintedItemSurface(module).Available,"tinted item surface audit identity-independent");
        }
        finally { module.Mvid=tintMvid; }
        var ivrType=itemRt.GetType("Sevo.Framework.Runtime.ItemVisualResources");
        Check(ivrType.Methods.Single(m=>m.Name=="ReadSmoothTintedMaterial").Body.Instructions.Any(x=>
            x.OpCode.Code==Code.Ldc_I4_1 || (x.OpCode.Code==Code.Ldc_I4 && Equals(x.Operand,1))),
            "ReadSmoothTintedMaterial references native ingot donor");
        Reject<ArgumentException>(()=>new BlockRepeatVisualOptions("",()=>null));
        Reject<ArgumentNullException>(()=>new BlockRepeatVisualOptions("section",null!));
        Reject<ArgumentOutOfRangeException>(()=>new BlockRepeatVisualOptions("section",()=>null,0));
        Reject<ArgumentOutOfRangeException>(()=>new BlockRepeatVisualOptions("section",()=>null,1,1));
        Check(Sections.Axis(0,0,0)<0 && Sections.Axis(1,1,0)<0 && Sections.Axis(0,16,0)<0,"single packed axis required");
        Check(Sections.GridAligned(32,0) && Sections.GridAligned(4,1) && !Sections.GridAligned(3,1),"integral grid steps");
        for(int axis=0;axis<3;axis++)
        {
            var scale=Sections.Offset(new Vector3i(0,3,0),axis);
            var data=new BrickInstanceData{scale=BrickInstanceData.PackScale(scale),brickId=12,gridLevel=3};
            var gpu=Sections.ForRendering(data,axis);
            Check(Sections.Axis(scale.x,scale.y,scale.z)==axis && Sections.Steps(data.Scale,axis)==3,"four bays on each axis");
            Check(gpu.scale==0 && gpu.brickId==12 && gpu.gridLevel==3 && data.scale!=0
                && Sections.ForRendering(data,-1).scale==data.scale,"fixed GPU copy, stock and physics unchanged");
            var steps=Enumerable.Range(options.RepeatStart,Sections.Steps(data.Scale,axis))
                .Select(i=>Sections.Offset(new Vector3i(0,32*i,0),axis)).ToArray();
            Check(steps.Select(v=>Sections.Steps(v,axis)).SequenceEqual(new[]{32,64,96}),"three one-meter offsets");
        }

        // CommandLinkData uses a Mono-only layout. Exercise the real catalog, then inspect
        // both public entry points without constructing game commands in the .NET test host.
        var catalog=new RegistrationCatalog();
        foreach(var kind in new[]{ContentKind.PreparedBlock,ContentKind.Functional})
        {
            var localName=kind.ToString().ToLowerInvariant();
            var section=new ContentDefinition("example.test:"+localName+"-section",1,_=>new object(),null,ContentKind.BlockRepeat);
            catalog.Register("example.test",localName,1,_=>new object(),null,kind,section);
            Reject<InvalidOperationException>(()=>catalog.Register("example.test",localName+"-section",1,_=>new object()));
        }
        var definitions=catalog.Seal();
        Check(definitions.Count==2 && definitions.All(d=>d.OwnedRepeat?.Kind==ContentKind.BlockRepeat && !d.RequiresWeaponAttachments),
            "ordinary and functional hosts reserve separate hidden identities");
        using var runtime=ModuleDefinition.ReadModule(typeof(ContractAudit).Assembly.Location);
        var api=runtime.GetType("Sevo.Framework.Runtime.ContentRegistration");
        foreach(var name in new[]{"RegisterBlock","RegisterFunctionalBlock"})
        {
            var entry=api.Methods.Single(m=>m.Name==name && m.Parameters.Last().ParameterType.Name=="FunctionalBlockOptions");
            Check(entry.Body.Instructions.Any(x=>x.Operand is MethodReference method && method.Name=="get_RepeatVisual")
                && entry.Body.Instructions.Any(x=>x.Operand is MethodReference method && method.Name=="get_PlacementGizmo")
                && entry.Body.Instructions.Any(x=>x.Operand is MethodReference called && called.Name=="RegisterPrepared"
                    && called.Parameters.Any(p=>p.Name=="placementGizmo" && p.ParameterType.Name=="BlockPlacementGizmoOptions")),name+" forwards section and gizmo options");
        }
        var material=runtime.GetType("Sevo.Framework.Runtime.VoxelVisualMaterial");
        Check(material.Methods.Count(m=>m.IsPublic && m.IsConstructor)==4 &&
            material.Methods.Single(m=>m.Name=="WithSurfaceMap").Parameters.Single().ParameterType.Name=="Texture2D",
            "legacy constructor set and map API");
        var convert=runtime.GetType("Sevo.Framework.Runtime.BlockVisualDefinition").Methods.Single(m=>m.Name=="ToAttachmentVisual");
        Check(convert.Body.Instructions.Any(x=>x.OpCode.Code==Code.Newobj && x.Operand is MethodReference ctor
            && ctor.Parameters.Single().ParameterType.Name=="BlockVisualDefinition"),"block slots bypass weapon truncation");

        var audit=ContractAudit.EvaluateBlockRepeats(module);
        Check(audit.Available,audit.Reason);
        var visualAudit=ContractAudit.EvaluateFunctionalBlockVisuals(module);
        Check(visualAudit.Available,visualAudit.Reason);
        var identity=module.Mvid;
        try
        {
            module.Mvid=Guid.NewGuid();
            Check(ContractAudit.EvaluateBlockRepeats(module).Available,"identity-independent");
            Check(ContractAudit.EvaluateFunctionalBlockVisuals(module).Available,"visual gizmo audit identity-independent");
        }
        finally { module.Mvid=identity; }
        var gizmoSetter=module.GetType("VoxelEngine.Brick").Methods.Single(m=>m.Name=="set_GizmoDisplayForward");
        try
        {
            gizmoSetter.IsPublic=false;
            Check(!ContractAudit.EvaluateFunctionalBlockVisuals(module).Available,"reject non-public placement gizmo setter");
        }
        finally { gizmoSetter.IsPublic=true; }
        void Mutate(Instruction instruction)
        {
            var op=instruction.OpCode;
            try
            {
                instruction.OpCode=OpCodes.Nop;
                Check(!ContractAudit.EvaluateBlockRepeats(module).Available,"reject changed "+op);
                Check(ContractAudit.EvaluateReceiverRepeats(module).Available,"receiver remains independent");
            }
            finally { instruction.OpCode=op; }
        }
        var brick=module.GetType("VoxelEngine.Brick");
        foreach(var name in new[]{"AddRepeatBrick","AddRepeatBrickToClipboard"})
            Mutate(brick.Methods.Single(m=>m.Name==name).Body.Instructions.Single(x=>x.OpCode.Code==Code.Newobj
                && x.Operand is MethodReference method && method.DeclaringType.FullName=="Vector3i"));
        Mutate(brick.Methods.Single(m=>m.Name=="GetRepeatBrickCount").Body.Instructions.Single(x=>x.OpCode.Code==Code.Sub));
        Mutate(module.GetType("VoxelEngine.BrickRenderData").Methods.Single(m=>m.IsConstructor).Body.Instructions
            .Single(x=>x.OpCode.Code==Code.Stfld && x.Operand is FieldReference field && field.Name=="scale"));
        var instance=module.GetType("VoxelEngine.BrickInstanceData");
        Mutate(instance.Methods.Single(m=>m.Name=="GetAabb").Body.Instructions.Single(x=>x.Operand is MethodReference method
            && method.Name=="set_max"));
        Mutate(instance.Methods.Single(m=>m.Name=="get_Scale").Body.Instructions.First(x=>x.OpCode.Code==Code.Shr));
        return checks;
    }
}
