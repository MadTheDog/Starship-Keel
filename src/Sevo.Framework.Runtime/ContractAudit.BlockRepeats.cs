using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Sevo.Framework.Sdk;

namespace Sevo.Framework.Runtime
{
    public static partial class ContractAudit
    {
        public static CapabilityResult EvaluateBlockRepeats(ModuleDefinition module)
        {
            const string capability="blockRepeats";
            const string brick="VoxelEngine.Brick", data="VoxelEngine.BrickInstanceData", coord="VoxelEngine.BrickCoord";
            const string record="VoxelEngine.BrickRenderData", renderer="VoxelEngine.EvoRenderer", ids="VoxelEngine.BrickIds";
            const string render="VoxelEngine.RenderableCullingData", list="System.Collections.Generic.List`1<VoxelEngine.BrickInstanceData>";
            const string i="System.Int32", u="System.UInt16", b="System.Boolean", v="System.Void", f="System.Single";
            try
            {
                void Require(bool ok,string reason)
                {
                    if(!ok) throw new InvalidOperationException(reason);
                }
                MethodDefinition Need(string owner,string name,bool isStatic,string result,params string[] args) =>
                    Method(module,owner,name,isStatic,result,args) is { HasBody:true } method ? method
                        : throw new InvalidOperationException("Missing block section contract: "+owner+"."+name);
                Instruction[] Body(MethodDefinition method) => method.Body.Instructions.Where(x=>x.OpCode.Code!=Code.Nop).ToArray();
                bool Field(Instruction x,Code code,string owner,string name,string type) =>
                    x.OpCode.Code==code && x.Operand is FieldReference field && field.DeclaringType.FullName==owner
                    && field.Name==name && field.FieldType.FullName==type;
                bool Calls(Instruction x,string owner,string name) => x.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj
                    && x.Operand is MethodReference called && called.DeclaringType.FullName==owner && called.Name==name;

                foreach(var dependency in new[]{EvaluateReceiverRepeats(module),EvaluateFunctionalBlockVisuals(module),EvaluateAttachmentVisuals(module)})
                    Require(dependency.Available,dependency.Reason);

                var scale=Body(Need(data,"get_Scale",false,"Vector3i"));
                Require(scale.Count(x=>Field(x,Code.Ldfld,data,"scale",u))==3
                    && scale.Count(x=>x.OpCode.Code==Code.And && Convert.ToInt32(x.Previous.Operand)==15)==3
                    && scale.Any(x=>x.OpCode.Code==Code.Shr && x.Previous.OpCode.Code==Code.Ldc_I4_4)
                    && scale.Any(x=>x.OpCode.Code==Code.Shr && x.Previous.OpCode.Code==Code.Ldc_I4_8),
                    "Native four-bit resize axes changed.");
                var bounds=Body(Need(data,"GetAabb",false,"Common.Aabb",b));
                Require(bounds.Any(x=>Calls(x,brick,"get_VoxelCollider"))
                    && bounds.Any(x=>Field(x,Code.Ldfld,brick,"CollisionScaleFactor",f))
                    && bounds.Any(x=>Calls(x,brick,"get_Unit"))
                    && bounds.Any(x=>Calls(x,data,"get_ScaleFloat") && Calls(x.Next,"UnityEngine.Vector3","op_Multiply")
                        && Calls(x.Next.Next,"UnityEngine.Vector3","op_Addition") && Calls(x.Next.Next.Next,"UnityEngine.Bounds","set_max")),
                    "Native host collision scale no longer extends the upper bound.");
                var count=Need(brick,"GetRepeatBrickCount",false,i,data);
                var loop=Body(count);
                Require(loop.Length==10 && Calls(loop[1],data,"get_Scale") && Field(loop[2],Code.Ldfld,"Vector3i","y",i)
                    && Field(loop[4],Code.Ldfld,brick,"repeatBrickEndOffset",i) && loop[5].OpCode.Code==Code.Add
                    && Field(loop[7],Code.Ldfld,brick,"repeatBrickStart",i) && loop[8].OpCode.Code==Code.Sub,
                    "Native repeat upper bound changed.");
                foreach(string name in new[]{"OnBrickRemoved","OnHealthUpdate","OnUpdateDynData","OnUpdateColor","UpdateRenderData"})
                    Require(module.GetType(brick).Methods.Where(m=>m.Name==name && m.HasBody).SelectMany(Body)
                        .Any(x=>Calls(x,brick,count.Name) && x.Next.OpCode.Code is Code.Ble or Code.Ble_S),
                        "Missing inclusive repeat loop in "+name);
                var studs=Body(Need("VoxelEngine.ResizeMode","get_unitStud",false,i));
                Require(studs.Any(x=>Equals(x.Operand,32f)) && studs.Any(x=>x.OpCode.Code==Code.Mul)
                    && studs.Any(x=>x.OpCode.Code==Code.Conv_I4),"Native stud conversion changed.");
                var grid=Body(Need(data,"GetGridSize",true,f,brick,i));
                Require(grid.Any(x=>Equals(x.Operand,2f)) && grid.Any(x=>Equals(x.Operand,0.125f))
                    && grid.Any(x=>Calls(x,"Unity.Mathematics.math","pow")),"Native grid step changed.");

                var clipboard=Need(brick,"AddRepeatBrickToClipboard",false,v,i,i,i,data,u,list);
                FunctionalCallIndex(Need(brick,"OnBrickAddedToClipboard",false,v,data,list),clipboard,requireUnique:false);
                foreach(var method in new[]{clipboard,Need(brick,"AddRepeatBrick",false,v,i,i,i,coord,u)})
                {
                    var body=Body(method);
                    var vector=body.Single(x=>x.OpCode.Code==Code.Newobj && Calls(x,"Vector3i",".ctor"));
                    int n=Array.IndexOf(body,vector);
                    Require(n>=5 && body.Any(x=>x.OpCode.Code==Code.Initobj && x.Operand is TypeReference type && type.FullName==data)
                        && body.Any(x=>x.OpCode.Code==Code.Ldarg_3 && x.Next.OpCode.Code==Code.Add)
                        && body[n-5].OpCode.Code==Code.Ldc_I4_0 && body[n-2].OpCode.Code==Code.Mul
                        && body[n-1].OpCode.Code==Code.Ldc_I4_0 && Calls(body[n+1],"Vector3i","op_Multiply")
                        && Calls(body[n+2],"Vector3i","op_Addition") && Field(body[n+3],Code.Stfld,data,"gridPosition","Vector3i")
                        && body.Any(x=>Calls(x,"VoxelEngine.ResizeMode","get_unitStud"))
                        && body.Any(x=>Calls(x,"UnityEngine.Mathf","RoundToInt"))
                        && body.Any(x=>x.OpCode.Code==Code.Ldarg_2 && x.Next.OpCode.Code is Code.Ble or Code.Ble_S)
                        && !body.Any(x=>Field(x,Code.Stfld,data,"scale",u)),
                        "Native section spacing or unscaled placement changed in "+method.Name);
                }

                var ctor=Need(record,".ctor",false,v,"System.UInt32","System.UInt32",data,i);
                Require(ctor.DeclaringType.IsValueType && module.GetType(data).IsValueType
                    && Body(ctor).Any(x=>Field(x,Code.Ldfld,data,"scale",u) && x.Previous.OpCode.Code==Code.Ldarg_3
                        && Field(x.Next,Code.Stfld,record,"scale","System.UInt32")),"Native GPU scale binding changed.");
                var register=module.GetType(brick).Methods.Single(m=>m.Name=="RegisterRenderData" && m.HasGenericParameters && m.HasBody);
                var publicRegister=Need(brick,"RegisterRenderData",false,v,data,renderer,i,ids+"&",b,b);
                Require(Body(publicRegister).Any(x=>Calls(x,brick,register.Name) && x.Operand is GenericInstanceMethod),
                    "Native render registration no longer uses the generic record writer.");
                var update=Need(brick,"UpdateBrickRenderData",false,i,data,renderer,i,ids);
                FunctionalCallIndex(Need(brick,"UpdateRenderData",false,v,data,renderer,i,ids,"VoxelEngine.VoxelEntity",b,b),update);
                foreach(var method in new[]{register,update})
                {
                    var body=Body(method);
                    var site=body.Single(x=>Calls(x,record,".ctor"));
                    Require(((MethodReference)site.Operand).FullName==ctor.FullName
                        && site.Previous.Previous.OpCode.Code==Code.Ldarg_1
                        && body.Skip(Array.IndexOf(body,site)+1).Any(x=>Calls(x,"VoxelEngine.BrickRenderDataResources",
                            method==register ? "SetData" : "SetDataImmediate")),"Native scale submission changed in "+method.Name);
                }
                var submit=Need(brick,"SetRenderData",true,i,render,data,renderer,i,i,b,b);
                var bind=Need(brick,"SetBrickData",true,v,render+"&",data,i,i,b);
                FunctionalCallIndex(submit,bind);
                Require(Body(bind).Any(x=>Calls(x,data,"GetAabb") && x.Previous.OpCode.Code==Code.Ldc_I4_1)
                    && Body(register).Any(x=>Calls(x,brick,submit.Name))
                    && module.GetType(brick).Methods.Single(m=>m.Name=="RegisterRenderDataForPreview").Body.Instructions
                        .Any(x=>Calls(x,brick,submit.Name)),"Native preview or culling binding changed.");
                return new CapabilityResult(capability,true,"Managed block sections, placement, clipboard, culling and render scale validated.");
            }
            catch(Exception exception) { return new CapabilityResult(capability,false,exception.Message); }
        }
    }
}
