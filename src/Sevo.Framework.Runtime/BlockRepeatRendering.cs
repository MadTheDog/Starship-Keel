using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using VoxelEngine;

namespace Sevo.Framework.Runtime
{
    internal static class BlockRepeatRendering
    {
        internal static int Axis(int x,int y,int z) =>
            (x,y,z) switch
            {
                (>0 and <=15,0,0) => 0,
                (0,>0 and <=15,0) => 1,
                (0,0,>0 and <=15) => 2,
                _ => -1
            };

        // Native dynamic grid sizes are 2^level / 8. The smallest size must already be integral in studs.
        internal static bool GridAligned(int unitStud,int minLevel) =>
            minLevel>=0 && unitStud>0 && (minLevel>=3 || unitStud%(8>>minLevel)==0);

        internal static int Steps(Vector3i scale,int axis) => axis==0 ? scale.x : axis==2 ? scale.z : scale.y;
        internal static Vector3i Offset(Vector3i native,int axis) => axis==0 ? new Vector3i(native.y,0,0)
            : axis==2 ? new Vector3i(0,0,native.y) : native;

        internal static void Install(Harmony harmony)
        {
            HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(BlockRepeatRendering),name);
            harmony.Patch(AccessTools.Constructor(typeof(BrickRenderData),new[]{typeof(uint),typeof(uint),typeof(BrickInstanceData),typeof(int)}),
                prefix:Hook(nameof(FixedHost)));
            harmony.Patch(AccessTools.Method(typeof(Brick),"AddRepeatBrick"),
                prefix:Hook(nameof(EntityRange)),transpiler:Hook(nameof(OrientStep)));
            harmony.Patch(AccessTools.Method(typeof(Brick),"AddRepeatBrickToClipboard"),
                prefix:Hook(nameof(ClipboardRange)),transpiler:Hook(nameof(OrientStep)));
            harmony.Patch(AccessTools.Method(typeof(Brick),"GetRepeatBrickCount"),prefix:Hook(nameof(SelectCount)));
            harmony.Patch(AccessTools.Method(typeof(Brick),"SetRenderData"),prefix:Hook(nameof(FilterPreview)));
        }

        // Registration and refresh both copy the instance into this constructor. SetBrickData
        // computes culling separately. Never alter the saved scale, bounds or collision data.
        internal static BrickInstanceData ForRendering(BrickInstanceData data,int axis)
        {
            if(axis>=0) data.scale=0;
            return data;
        }

        private static void FixedHost(ref BrickInstanceData __2)
        {
            if(__2.scale!=0 && __2.Brick is { repeatBrickId: >0 } host)
                __2=ForRendering(__2,FunctionalStockTemplate.BlockAxis(host));
        }

        // Preview shares one GPU transform between host and section. Avoid drawing an
        // extra overlapping section at the origin. Placed children have their own IDs.
        private static bool FilterPreview(RenderableCullingData __0,BrickInstanceData __1)
        {
            if(__0.clusterCount==0 || __1.Brick is not { repeatBrickId: >0 } host
                || FunctionalStockTemplate.BlockAxis(host)<0) return true;
            var section=Brick.BRICK_INDEX[host.repeatBrickId].VoxelMesh.renderData1;
            return section.clusterCount==0 || __0.clusterStart!=section.clusterStart || __0.clusterCount!=section.clusterCount;
        }

        private static void EntityRange(Brick __instance,ref int __0,ref int __1,BrickCoord __3)
            => Range(__instance,__3.brickData,ref __0,ref __1);

        private static void ClipboardRange(Brick __instance,ref int __0,ref int __1,BrickInstanceData __3)
            => Range(__instance,__3,ref __0,ref __1);

        private static void Range(Brick host,BrickInstanceData data,ref int start,ref int end)
        {
            int axis=FunctionalStockTemplate.BlockAxis(host);
            if(axis<0) return;
            start=host.repeatBrickStart; // Native single-ID clipboard path passes zero.
            end=Steps(data.Scale,axis)+host.repeatBrickEndOffset;
        }

        // Native removal, paint and render loops use an inclusive upper bound.
        private static bool SelectCount(Brick __instance,BrickInstanceData __0,ref int __result)
        {
            int axis=FunctionalStockTemplate.BlockAxis(__instance);
            if(axis<0) return true;
            __result=Steps(__0.Scale,axis)+__instance.repeatBrickEndOffset-__instance.repeatBrickStart;
            return false;
        }

        private static Vector3i Orient(Vector3i native,Brick host) => Offset(native,FunctionalStockTemplate.BlockAxis(host));

        private static IEnumerable<CodeInstruction> OrientStep(IEnumerable<CodeInstruction> instructions)
        {
            var body=instructions.ToList();
            var ctor=AccessTools.Constructor(typeof(Vector3i),new[]{typeof(int),typeof(int),typeof(int)});
            int site=body.FindIndex(i=>i.opcode==OpCodes.Newobj && Equals(i.operand,ctor));
            if(site<5 || site+1>=body.Count || site!=body.FindLastIndex(i=>i.opcode==OpCodes.Newobj && Equals(i.operand,ctor))
                || body[site-1].opcode!=OpCodes.Ldc_I4_0 || body[site-2].opcode!=OpCodes.Mul
                || body[site-5].opcode!=OpCodes.Ldc_I4_0 || !body[site+1].Calls(AccessTools.Method(typeof(Vector3i),
                    "op_Multiply",new[]{typeof(UnityEngine.Quaternion),typeof(Vector3i)})))
                throw new InvalidOperationException("Native rotated section offset changed.");
            body.Insert(site+1,new CodeInstruction(OpCodes.Ldarg_0));
            body.Insert(site+2,new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(BlockRepeatRendering),nameof(Orient))));
            return body;
        }
    }
}
