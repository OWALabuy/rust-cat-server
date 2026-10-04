#!/usr/bin/env python3
"""Run both plugins' production weighted selection and queued-tier migration."""
from pathlib import Path
import argparse,re,subprocess,tempfile
root=Path(__file__).resolve().parents[1]
a=argparse.ArgumentParser();a.add_argument('--dotnet',default='dotnet');args=a.parse_args()
def method(s,n):
 m=re.search(r'        (?:    )?(?:private|public) (?:static )?[^\n]+ '+n+r'\(',s);start=m.start();op=s.index('{',start);semi=s.find(';',start,op)
 if semi>=0:return s[start:semi+1]
 i=op+1;d=1
 while d:d+=(s[i]=='{')-(s[i]=='}');i+=1
 return s[start:i]
for name in ['ConvoyEvent','ArmoredTrainEvent']:
 s=(root/'src/plugins'/f'{name}.cs').read_text()
 methods=next(line for line in s.splitlines() if 'public static Dictionary<string,int> DefaultTierWeights()' in line)+'\n'+'\n'.join(method(s,n) for n in ['ValidateTierWeights','TierEnabled','WeightedTier'])
 code='''using System;using System.Linq;using System.Collections.Generic;
 namespace UnityEngine{static class Random{public static float value=.9f;}}
 class T{
 class Rules{METHODS}
 class Settings{[Newtonsoft.Json.JsonProperty(ObjectCreationHandling=Newtonsoft.Json.ObjectCreationHandling.Replace)]public Dictionary<string,int> AutomaticTierWeights=Rules.DefaultTierWeights();}
 class Ledger{public string NextTier="normal";public bool Announced=true;public double Deadline=1234;}
 Settings settings=new();Ledger ledger=new();int saves;void Save(){saves++;}
 REFRESH
 static void Check(bool b,string text){if(!b)throw new Exception(text);Console.WriteLine("PASS "+text);}
 static void Main(){
 var t=new T();t.settings=Newtonsoft.Json.JsonConvert.DeserializeObject<Settings>("{\\\"AutomaticTierWeights\\\":{\\\"heavy\\\":15,\\\"hell\\\":5}}");var w=t.settings.AutomaticTierWeights;
 Check(w.Count==2&&!w.ContainsKey("normal"),"JSON partial dictionary replaces defaults instead of silently enabling low tiers");
 Check(Newtonsoft.Json.JsonConvert.DeserializeObject<Settings>("{}").AutomaticTierWeights["normal"]==50,"legacy config with whole field absent keeps old distribution");int heavy=0,hell=0;
 for(int i=0;i<10000;i++){var key=Rules.WeightedTier(w,i/10000.0);if(key=="heavy")heavy++;else if(key=="hell")hell++;else throw new Exception(key);}
 Check(heavy==7500&&hell==2500,"disabled low tiers never draw; preserved 3:1 high-tier ratio");
 Check(Rules.WeightedTier(w,0)=="heavy"&&Rules.WeightedTier(w,.75)=="hell"&&Rules.WeightedTier(w,1)=="hell","endpoints and exact boundary");
 Check(Rules.WeightedTier(new Dictionary<string,int>{{"hell",1}},.2)=="hell","omitted tiers have zero weight");
 foreach(var bad in new[]{new Dictionary<string,int>(),new Dictionary<string,int>{{"heavy",0}},new Dictionary<string,int>{{"heavy",-1},{"hell",1}},new Dictionary<string,int>{{"typo",1}}}){bool threw=false;try{Rules.ValidateTierWeights(bad);}catch(ArgumentException){threw=true;}Check(threw,"invalid weights rejected");}
 Check(Rules.WeightedTier(new Dictionary<string,int>{{"heavy",int.MaxValue},{"hell",int.MaxValue}},.75)=="hell","sum cannot overflow int");
 t.RefreshScheduledTier();Check(t.ledger.NextTier=="hell"&&!t.ledger.Announced&&t.ledger.Deadline==1234&&t.saves==1,"disabled queued tier replaced without resetting deadline");
 t.ledger.NextTier="heavy";t.ledger.Announced=true;t.RefreshScheduledTier();Check(t.ledger.NextTier=="heavy"&&t.ledger.Announced&&t.saves==1,"allowed queued tier and existing notice retained");
 }
 }'''.replace('METHODS',methods).replace('REFRESH',method(s,'RefreshScheduledTier'))
 with tempfile.TemporaryDirectory(prefix='tier-weights-') as d:
  p=Path(d);(p/'NuGet.Config').write_text('<configuration><packageSources><clear/></packageSources></configuration>');(p/'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>' + str(root/'RustDedicated_Data/Managed/Newtonsoft.Json.dll') + '</HintPath></Reference></ItemGroup></Project>');(p/'Program.cs').write_text(code)
  subprocess.run([args.dotnet,'run','--project',str(p/'Test.csproj'),'--verbosity','quiet'],check=True)
 print('PASS',name)
