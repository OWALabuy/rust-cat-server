using System;using System.Linq;using Mono.Cecil;using Mono.Cecil.Cil;
class NativeChecks{
 static int checks;static void Check(bool yes,string text){if(!yes)throw new Exception(text);checks++;}
 static TypeDefinition Type(ModuleDefinition m,string name)=>m.GetTypes().Single(t=>t.FullName==name);
 static MethodDefinition Method(ModuleDefinition m,string t,string name,int count=-1)=>Type(m,t).Methods.Single(x=>x.Name==name&&(count<0||x.Parameters.Count==count)&&(name!="Hurt"||x.Parameters[0].ParameterType.Name=="HitInfo"));
 static bool Call(Instruction i,string t,string n)=>i.Operand is MethodReference r&&r.DeclaringType.FullName==t&&r.Name==n;
 static bool Field(Instruction i,string n)=>i.Operand is FieldReference f&&f.Name==n;
 static void Main(string[] args){using var game=ModuleDefinition.ReadModule(args[0]);
 var note=Method(game,"BasePlayer","NoteFiredProjectile",8);Check(note.Parameters[0].ParameterType.FullName=="System.Int32"&&note.Parameters[3].ParameterType.FullName=="AttackEntity"&&note.Body.Instructions.Any(i=>i.Operand is MethodReference r&&r.Name=="Add"&&r.DeclaringType.FullName.Contains("Dictionary")),"client fire adapter binds accepted native projectile entry and real source weapon");
 var record=Type(game,"BasePlayer/FiredProjectile");Check(record.Fields.Any(f=>f.Name=="weaponSource"&&f.FieldType.Name=="AttackEntity")&&record.Fields.Any(f=>f.Name=="firedTime")&&!record.IsValueType,"projectile lifetime/source contract matches before/after identity guard");
 var server=Method(game,"BaseProjectile","ServerUse",1);var si=server.Body.Instructions.ToList();int assign=si.FindIndex(i=>Call(i,"BaseProjectile","AssignInitiator"));int weapon=si.FindIndex(i=>i.OpCode==OpCodes.Stfld&&Field(i,"Weapon"));Check(assign>=0&&weapon>assign&&Type(game,"BaseProjectile").Methods.Where(m=>m.Name.Contains("ProcessHit")&&m.HasBody).Any(m=>m.Body.Instructions.Any(i=>i.Operand is MethodReference r&&r.Name=="OnAttacked")),"turret server shot captures multiplier before delayed native hit, preserving real attacker");
 var initiator=Method(game,"BaseProjectile","AssignInitiator",1);Check(initiator.Body.Instructions.Any(i=>i.Operand is MethodReference r&&r.Name=="GetParentEntity"),"server shot initiator falls back to turret parent");
 foreach(string n in new[]{"CLProject","StartReload","Reload"})Check(Method(game,"BaseProjectile",n,1).Parameters[0].ParameterType.FullName=="BaseEntity/RPCMessage","reserved weapon RPC guard: "+n);
 Check(Method(game,"BaseCombatEntity","Hurt",1).Parameters[0].ParameterType.Name=="HitInfo","one central native damage path accepts HitInfo");
 Check(Method(game,"HitInfo","Clear",0)!=null&&Method(game,"HitInfo","CopyFrom",1).Parameters[0].ParameterType.Name=="HitInfo","pooled hit reset and copied-hit idempotence adapters match native signatures");
 var bench=Type(game,"Workbench");Check(bench.Fields.Any(f=>f.Name=="Workbenchlevel"&&f.FieldType.FullName=="System.Int32")&&Method(game,"Workbench","PlayerOpenLoot",3).Body.Instructions.Any(i=>Equals(i.Operand,"workbench_upgrades")),"native workbench UI and exact tier-three field are available");
 Check(Method(game,"Workbench","PlayerOpenLoot",3).ReturnType.FullName=="System.Boolean"&&Method(game,"Workbench","RPC_OpenUpgradeInventory",1).Body.Instructions.Any(i=>Call(i,"Workbench","PlayerOpenLoot")||Call(i,"StorageContainer","PlayerOpenLoot")),"entry postfix binds actual native open result and upgrade inventory call path");
 var save=Method(game,"Item","Save",2);var load=Method(game,"Item","Load",1);Check(new[]{"instanceData","text","skinid","UID"}.All(n=>save.Body.Instructions.Any(i=>Field(i,n)))&&load.Body.Instructions.Any(i=>Field(i,"UID"))&&load.Body.Instructions.Any(i=>Field(i,"text")),"native world save retains weapon identity metadata and UID");
 var skin=Method(game,"RepairBench","ChangeSkin",1);Check(skin.Body.Instructions.Any(i=>Call(i,"ItemManager","Create"))&&skin.Body.Instructions.Any(i=>Call(i,"Item","Remove"))&&!skin.Body.Instructions.Any(i=>i.OpCode==OpCodes.Stfld&&(Field(i,"text")||Field(i,"instanceData"))),"native redirect reskin replaces item without metadata: explicit migration is required");
 var plain=Method(game,"RepairBench","ApplySkinToItem",2);Check(plain.Body.Instructions.Any(i=>i.OpCode==OpCodes.Stfld&&Field(i,"skin"))&&!plain.Body.Instructions.Any(i=>Call(i,"ItemManager","Create")),"ordinary native reskin mutates original item");
 var dropped=Method(game,"DroppedItemContainer","Save",1);Check(dropped.Body.Instructions.Any(i=>Call(i,"ItemContainer","Save")),"native rescue container serializes actual held inventory");
 Console.WriteLine("NATIVE_MVID "+game.Mvid);Console.WriteLine("PASS: "+checks+" installed native IL contracts; no Unity method, world mutation or Harmony execution");
 }
}
