        private static Recipe[] Recipes;
        private static int checks;
        private static void Check(bool value,string label) { if(!value)throw new Exception(label);checks++; }
        private static Plan Example(ulong first=10,int from=-1,string gun=null)
        {
            var p=new Plan{Id=Guid.NewGuid().ToString("N"),GunId=gun??Guid.NewGuid().ToString("N"),Player=1,MainUid=1,From=from,To=from+1,Fee=Recipes[from+1].Coins,Before=50000.01m,MainPayload="AQ=="};
            for(int n=0;n<Recipes[from+1].Guns;n++)p.Inputs.Add(new Input{Uid=first+(ulong)n,Payload="AQ==",Position=n});return p;
        }
        static void Main(string[] args)
        {
            Recipes=RecipeTable.Load(args[1]);string root=args[0];Directory.CreateDirectory(root);string file=Path.Combine(root,"forge.json");
            string header="level,multiplier,materials,coins\n";
            var parsed=RecipeTable.Parse("\uFEFF\r\n\"level\",\"multiplier\",\"materials\",\"coins\"\r\n1,7,1,123\r\n\r\n2,35,3,456\r\n");
            Check(parsed.Length==2&&parsed[0].Multiplier==7&&parsed[1].Multiplier==35&&parsed[0].Coins==123,"CSV accepts BOM/CRLF/quoted numeric cells, custom row count and multipliers beyond prior cap");
            foreach(string bad in new[]{"",header,"level,multiplier,materials,fee\n1,2,2,300",header+"2,2,2,300",header+"1,1,2,300",header+"1,2,0,300",header+"1,2,24,300",header+"1,2,2,0",header+"1,2,2,-1",header+"1,2,2,1.5",header+"1,2,2,999999999999",header+"1,2,2,300,extra",header+"1,2,2,300\n2,2,2,500",header+"1,2,2,300\n1,3,2,500",header+"1,\"2,2,300",new string('x',65537)})
            {bool invalid=false;try{RecipeTable.Parse(bad);}catch(InvalidDataException){invalid=true;}Check(invalid,"bad CSV closes instead of selecting partial/default recipes");}
            bool missing=false;try{RecipeTable.Load(Path.Combine(root,"missing.csv"));}catch(InvalidDataException){missing=true;}Check(missing,"missing CSV cannot fall back to embedded costs");
            var store=new ForgeStore(file,"world",Recipes);var baseline=File.ReadAllBytes(file);var p=Example();
            Check(!store.NeedsStartupScan,"brand-new empty ledger needs no global entity scan");
            Check(Recipes.Sum(r=>r.Guns)==130&&Recipes.Sum(r=>r.Coins)==30000&&Recipes.All(r=>r.Guns+1<=24)&&Recipes.Last().Multiplier==20,"approved recipe totals/carry boundary");
            Check(store.Begin(p)&&store.Progress[p.Id].Phase=="prepared"&&store.Sources.Count==2,"intent and exact donor identities durable before payment");
            Check(store.NeedsStartupScan,"even a prepared input receipt requires world reconciliation on reload");
            Check(File.ReadAllBytes(file).SequenceEqual(baseline)&&store.Journal.Bytes<4096,"hot intent appends current operation without rewriting history");
            var prepared=new ForgeStore(file,"world",Recipes);Check(prepared.Progress[p.Id].Phase=="prepared"&&prepared.Plans[p.Id].Before==50000.01m,"cold replay retains uncertain intent and exact cents");
            Check(!prepared.Activate(p,true)&&!prepared.Activate(p,false),"prepared intent cannot deliver unpaid upgrade");
            Check(prepared.Step(p.Id,"paid")&&prepared.Activate(p,false),"persisted wallet confirmation precedes pending level");
            string token=prepared.Token(p.GunId);Check(prepared.Identify(token,out var id)&&id==p.GunId&&prepared.Guns[id].State=="pending","identity alone is not an active bonus while delivery pending");
            Check(!prepared.Step(p.Id,"cancelled"),"paid operation cannot be silently cancelled/refunded");
            Check(prepared.Step(p.Id,"applying",1,"return")&&prepared.Activate(p,true),"exact native input/return progress reaches one active level");
            var done=new ForgeStore(file,"world",Recipes);Check(done.Guns[p.GunId].Level==0&&done.Guns[p.GunId].Revision==1&&done.Progress[p.Id].Phase=="done"&&done.Identify(token,out _),"completed level/token/receipt survive cold start");
            Check(!done.Step(p.Id,"paid")&&!done.Activate(p,false)&&!done.Activate(p,true),"repeat callbacks cannot re-open a completed payment or delivery");
            var reused=Example();Check(!done.Begin(reused),"already consumed donor IDs cannot be charged a second time");
            var next=Example(100,0,p.GunId);Check(done.Begin(next)&&done.Step(next.Id,"cancelled"),"prepayment cancellation is explicit and durable");
            Check(!done.Sources.ContainsKey(100),"cancelled unpaid material remains usable in the same instance");
            var retry=Example(100,0,p.GunId);Check(done.Begin(retry)&&done.Step(retry.Id,"paid")&&done.Activate(retry,false)&&done.Activate(retry,true),"later legitimate upgrade consumes new donors and advances exactly one level");
            Check(done.Guns[p.GunId].Level==1&&done.Guns[p.GunId].Revision==2,"gun revision advances once per actual upgrade");
            Check(!done.Identify(token.Substring(0,token.Length-1)+"?",out _)&&!done.Identify("M249 · 20倍",out _)
                  && !done.Identify("M249 · ×20", out _),"forged token and visible name cannot grant power");
            var other=new ForgeStore(Path.Combine(root,"next.json"),"next-world",Recipes);Check(!other.Identify(token,out _),"new save namespace rejects former gun identity");
            var beforeMap=File.ReadAllBytes(file);bool rejected=false;try{new ForgeStore(file,"other",Recipes);}catch{rejected=true;}
            Check(rejected&&File.ReadAllBytes(file).SequenceEqual(beforeMap),"map mismatch preserves ledger evidence instead of resetting weapons");
            var skin=new SkinRecord{Id=Guid.NewGuid().ToString("N"),GunId=p.GunId,OldUid=1,Player=1,Phase="prepared",Payload="AQ=="};
            Check(done.Write(new Dictionary<string,object>{{"skin:"+skin.Id,skin}}),"native skin replacement intent precedes destructive conversion");
            var skinned=new ForgeStore(file,"world",Recipes);Check(skinned.Skins[skin.Id].Phase=="prepared"&&skinned.Guns[p.GunId].Level==1,"interrupted skin migration retains original identity/level/input evidence");
            string oldToken=skinned.Token(p.GunId);
            Check(skinned.Rebind(p.GunId,oldToken,1,777,out var movedToken)&&skinned.Identify(movedToken,out _)&&!skinned.Identify(oldToken,out _)&&skinned.Guns[p.GunId].Uid==777,"trusted native reconstruction rotates identity and rejects old serialized copies");
            Check(!skinned.Rebind(p.GunId,oldToken,1,888,out _),"replaying former restoration token cannot mint another valid gun");
            var recovery=Example(3000);Check(skinned.Begin(recovery)&&skinned.Step(recovery.Id,"review")&&!skinned.ResumePaid(recovery),"uncertain payment review cannot resume as paid");
            var paidRecovery=Example(4000);Check(skinned.Begin(paidRecovery)&&skinned.Step(paidRecovery.Id,"paid")&&skinned.Step(paidRecovery.Id,"review")&&skinned.ResumePaid(paidRecovery)&&!skinned.ResumePaid(paidRecovery),"durably paid intact-input recovery resumes once without another fee");
            // Large unrelated history cannot grow the bytes serialized for one current operation.
            for(int i=0;i<3000;i++){var g=new Gun{Id=Guid.NewGuid().ToString("N"),Level=0,Revision=1,Uid=(ulong)(50000+i)};skinned.Guns[g.Id]=g;}
            long size=skinned.Journal.Bytes;var isolated=Example(1000);Check(skinned.Begin(isolated)&&skinned.Journal.Bytes-size<4096,"3000 unrelated guns do not enlarge intent append");
            var changed=Recipes.Select(r=>new Recipe(r.Multiplier,r.Guns==23?22:r.Guns+1,r.Coins+1)).ToArray();
            var repriced=new ForgeStore(file,"world",changed);
            Check(repriced.Plans[p.Id].Fee==300&&repriced.Plans[p.Id].Inputs.Count==2&&repriced.Progress[p.Id].Phase=="done","cost/material edits preserve exact historical receipts across real-file cold replay");
            Check(repriced.Step(paidRecovery.Id,"review")&&repriced.ResumePaid(paidRecovery)&&repriced.Plans[paidRecovery.Id].Fee==Recipes[0].Coins&&repriced.Plans[paidRecovery.Id].Inputs.Count==Recipes[0].Guns,"already-paid intact order resumes its frozen cost and inputs after table repricing");
            var incompatible=File.ReadAllBytes(file);bool tooShort=false;try{new ForgeStore(file,"world",Recipes.Take(1).ToArray());}catch(InvalidDataException){tooShort=true;}
            Check(tooShort&&File.ReadAllBytes(file).SequenceEqual(incompatible),"removing a referenced level refuses before overwriting ledger baseline");
            string jf=file+".journal";var snapshot=File.ReadAllBytes(file);
            using(var held=new FileStream(jf,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Check(!skinned.Step(isolated.Id,"paid")&&skinned.Failed&&!skinned.Activate(isolated,false),"real journal failure latches closed before delivery");
            Check(File.ReadAllBytes(file).SequenceEqual(snapshot),"uncertain journal write never overwrites good baseline");
            var stable=new ForgeStore(file,"world",Recipes);Check(stable.Progress[isolated.Id].Phase=="prepared","failed paid write recovers last durable phase");
            var bytes=File.ReadAllBytes(jf);if(bytes.Length==0){var extra=Example(2000);Check(stable.Begin(extra),"prepare corruption fixture");bytes=File.ReadAllBytes(jf);}
            bytes[12]^=1;File.WriteAllBytes(jf,bytes);rejected=false;try{new ForgeStore(file,"world",Recipes);}catch{rejected=true;}
            Check(rejected&&File.ReadAllBytes(jf).SequenceEqual(bytes),"complete corrupt frame preserves evidence and refuses new ledger");
            Console.WriteLine("PASS: "+checks+" production real-file ledger/identity/phase/cancellation/wipe/fault and bounded-append checks");
        }
