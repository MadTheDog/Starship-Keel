using System;
using System.IO;
using System.Linq;
using BepInEx;
using Manager;
using Sevo.Framework.Runtime;
using Sevo.Framework.Sdk;
using UnityEngine;
using VoxelEngine;

namespace Sevo.Framework.BlockGeometryProbe
{
    [BepInPlugin(Id, "Keel managed collider regression fixture", "0.1.0")]
    [BepInDependency(Plugin.Id)]
    public sealed class Probe : BaseUnityPlugin
    {
        private const string Id = "example.keel.blockgeometry";
        private bool reported;
        private static Bounds SingleBounds => new Bounds(new Vector3(0.375f,0.5f,-0.25f),new Vector3(0.5f,1f,0.75f));
        private static Bounds StepBounds => new Bounds(new Vector3(0f,0.75f,0f),new Vector3(0.5f,0.5f,0.5f));
        private static Bounds BaseBounds => new Bounds(Vector3.zero,Vector3.one);
        private sealed class Behavior : FunctionalBlockBehavior { }

        private void Awake()
        {
            ContentRegistration.RegisterBlock(Id,"singleton",1,"Keel offset cylinder probe",() => TabHull.HULL_A,
                new FunctionalBlockOptions { Collider = new CompoundColliderDefinition(new[] {
                    new CompoundColliderSubShape(ColliderShapeCommon.Shape.cylinderY,SingleBounds) }) });
            ContentRegistration.RegisterFunctionalBlock(Id,"compound",1,"Keel stepped collider probe",() => TabHull.HULL_A,
                _ => new Behavior(),new FunctionalBlockOptions { Collider = new CompoundColliderDefinition(new[] {
                    new CompoundColliderSubShape(ColliderShapeCommon.Shape.box,BaseBounds),
                    new CompoundColliderSubShape(ColliderShapeCommon.Shape.wedge,StepBounds,true) }), SelectVisual=Visual });
        }

        private static BlockVisualDefinition Visual()
        {
            var mesh = new Mesh { name="Stepped collider fixture triangle" };
            mesh.vertices=new[] {Vector3.zero,Vector3.right*0.3f,Vector3.up*0.3f};
            mesh.normals=Enumerable.Repeat(Vector3.forward,3).ToArray();
            mesh.tangents=Enumerable.Repeat(new Vector4(1,0,0,1),3).ToArray();
            mesh.uv=new[] {Vector2.zero,Vector2.right,Vector2.up};
            mesh.triangles=new[] {0,1,2};
            return new BlockVisualDefinition(mesh,new[] {0},new[] {
                new VoxelVisualMaterial(0,new Color32(255,100,30,255),paintable:true,emission:64) });
        }

        private void Update()
        {
            if(reported || Time.frameCount % 10 != 0 || !BrickCollider.Datas.IsCreated) return;
            var state=Environment.GetEnvironmentVariable("SEVO_PLATFORM_STATE_DIR");
            if(string.IsNullOrEmpty(state)) return;
            var path=Path.Combine(state,"registry.json");
            if(!File.Exists(path)) return;
            var keys=RegistryJson.Read(File.ReadAllText(path)).Mappings.Where(m=>m.Owner==Id && !m.Tombstone)
                .ToDictionary(m=>m.Key,m=>m.Id);
            if(!keys.TryGetValue(Id+":singleton",out var singleId) || !keys.TryGetValue(Id+":compound",out var multiId)) return;
            var single=Brick.BRICK_INDEX[singleId];
            var multi=Brick.BRICK_INDEX[multiId];
            if(single?.VoxelCollider?.subShapes==null || multi?.VoxelCollider?.subShapes==null) return;
            reported=true;
            var one=BrickCollider.Datas[singleId];
            var first=BrickCollider.Datas[multiId];
            bool hasSecond=first.nextShapeId>=0 && first.nextShapeId<BrickCollider.Datas.Length;
            var second=hasSecond ? BrickCollider.Datas[first.nextShapeId] : default;
            bool passed=singleId!=multiId && single.VoxelCollider.subShapes.Length==1 && multi.VoxelCollider.subShapes.Length==2
                && one.shape==ColliderShapeCommon.Shape.cylinderY && one.bounds.Equals(SingleBounds) && one.nextShapeId==-1
                && first.shape==ColliderShapeCommon.Shape.box && first.bounds.Equals(BaseBounds) && hasSecond
                && second.shape==ColliderShapeCommon.Shape.wedge && second.bounds.Equals(StepBounds) && second.skipCollision && second.nextShapeId==-1
                && multi.IsCommand && multi.VoxelMesh.Mesh.vertexCount==3 && multi.VoxelMesh.Mesh.name.Contains(Id);
            Logger.LogInfo($"BLOCK_GEOMETRY passed={passed} singleton={singleId} shape={one.shape} center={one.bounds.center} size={one.bounds.size} compound={multiId} first={first.shape} nextRow={first.nextShapeId} second={second.shape} skip={second.skipCollision} mesh={multi.VoxelMesh.Mesh.name} vertices={multi.VoxelMesh.Mesh.vertexCount} materials={multi.VoxelMaterials.Length}");
        }
    }
}
