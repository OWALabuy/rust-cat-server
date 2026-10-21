#!/usr/bin/env python3
"""Real temporary-file corruption/recovery and scale tests for the embedded journal."""
import argparse
from pathlib import Path
import subprocess
import tempfile

ROOT=Path(__file__).resolve().parents[1]
CODE=r'''
using System;using System.IO;using System.Collections.Generic;using System.Linq;using Newtonsoft.Json;using Newtonsoft.Json.Linq;
class Test {
 JOURNAL
 static int checks;static string root;static void Check(bool ok,string why){checks++;if(!ok)throw new Exception(why);}
 static void Reject(Action action,string why){bool failed=false;try{action();}catch{failed=true;}Check(failed,why);}
 static Dictionary<string,int> data=new();static long checkpoint;static int snapshots;
 static void Write(long seq){snapshots++;checkpoint=seq;var temp=Path.Combine(root,"snapshot.new");File.WriteAllText(temp,JsonConvert.SerializeObject(data));File.Move(temp,Path.Combine(root,"snapshot"),true);}
 static RecordJournal Open(string path,string scope="world",long? seq=null)=>new RecordJournal(path,scope,seq??checkpoint,(key,value)=>data[key]=value.ToObject<int>());
 static void RawFrame(string path,string json){byte[] bytes=System.Text.Encoding.UTF8.GetBytes(json);using(var stream=File.Create(path))using(var writer=new BinaryWriter(stream))using(var hash=System.Security.Cryptography.SHA256.Create()){writer.Write(bytes.Length);writer.Write(~bytes.Length);writer.Write(bytes);writer.Write(hash.ComputeHash(bytes));}}
 static void Main(string[] args){root=args[0];Directory.CreateDirectory(root);string path=Path.Combine(root,"state.journal");
 var log=Open(path);log.Checkpoint(Write,true);Check(snapshots==1&&log.Bytes==0,"baseline snapshot");
 log.Append("first",1);long firstBytes=log.Bytes;data["first"]=1;log.Append("last",2);data["last"]=2;var full=File.ReadAllBytes(path);
 Check(log.Sequence==2&&snapshots==1,"append does not checkpoint history");
 for(int i=(int)firstBytes;i<full.Length;i++){File.WriteAllBytes(path,full.Take(i).ToArray());data.Clear();var recovered=Open(path);Check(recovered.Sequence==1&&data["first"]==1&&!data.ContainsKey("last"),"every truncated-tail boundary preserves previous commit");
 if(i>firstBytes){Reject(()=>recovered.Append("blocked",3),"partial tail cannot accept a hidden append");recovered.Checkpoint(Write,true);recovered.Append("repaired",3);Check(recovered.Sequence==2,"repair checkpoint permits append");checkpoint=0;}}
 File.WriteAllBytes(path,full);checkpoint=0;data.Clear();log=Open(path);Check(data["last"]==2,"complete state restored");
 var bad=(byte[])full.Clone();bad[9]^=1;File.WriteAllBytes(path,bad);Reject(()=>Open(path),"complete payload corruption fails closed");
 bad=(byte[])full.Clone();bad[0]^=1;File.WriteAllBytes(path,bad);Reject(()=>Open(path),"length corruption cannot masquerade as truncated tail");
 File.WriteAllBytes(path,full.Skip((int)firstBytes).ToArray());Reject(()=>Open(path),"sequence gap");
 File.WriteAllBytes(path,full);log=Open(path);Reject(()=>log.Checkpoint(seq=>{Write(seq);throw new IOException("crash after replace");}),"checkpoint interrupted after atomic snapshot replacement");
 data.Clear();var snapshot=JObject.Parse(File.ReadAllText(Path.Combine(root,"snapshot")));foreach(var pair in snapshot)data[pair.Key]=pair.Value.ToObject<int>();
 var preserved=data.ToDictionary(x=>x.Key,x=>x.Value);var after=Open(path);Check(after.Sequence==2&&data.Count==preserved.Count&&data["last"]==2,"retained journal below snapshot cannot regress state");after.Checkpoint(Write);Check(new FileInfo(path).Length==0,"checkpoint truncates journal after snapshot");int count=snapshots;after.Checkpoint(Write);Check(snapshots==count,"idle checkpoint does not rewrite snapshot");
 // Snapshot failure must retain every byte and prohibit checkpointing uncertain memory.
 after.Append("pending",7);var before=File.ReadAllBytes(path);Reject(()=>after.Checkpoint(seq=>throw new IOException("disk refused")),"snapshot I/O error");Check(File.ReadAllBytes(path).SequenceEqual(before),"failed snapshot preserves journal");Reject(()=>after.Append("later",8),"failed journal stays closed");
 // Cross-scope history never enters the new world; a baseline seals it before new appends.
 checkpoint=0;data.Clear();var other=Open(path,"other",0);Check(other.Sequence==0&&data.Count==0,"old scope excluded");other.Checkpoint(Write,true);other.Append("newworld",9);data.Clear();var reloaded=Open(path,"other",0);Check(data["newworld"]==9&&reloaded.Sequence==1,"new scope reuses sequence safely");
 // The 27-entity native batch is one durable frame, independent of history size.
 File.Delete(path);checkpoint=0;data.Clear();for(int i=0;i<100000;i++)data["history"+i]=i;log=Open(path);log.Checkpoint(Write,true);count=snapshots;
 var batch=new Dictionary<string,object>();for(int i=0;i<27;i++)batch["box"+i]=i;log.Append(batch);Check(log.Sequence==1&&snapshots==count&&log.Bytes<2048,"27 rewards use one small frame with 100000 historical records");
 string failedPath=Path.Combine(root,"unwritable.journal");Directory.CreateDirectory(failedPath);var failed=Open(failedPath,"fail",0);Reject(()=>failed.Append("first",1),"append path failure");Check(failed.Sequence==0,"failed append cannot advance sequence");Reject(()=>failed.Checkpoint(Write,true),"failed append cannot checkpoint uncertain memory");
 string literalsPath=Path.Combine(root,"literals.journal");var literals=new RecordJournal(literalsPath,"literals",0,(key,value)=>{});decimal exact=100000000000000.02m;string stamp="2026-10-22T12:34:56.1234567+08:00";literals.Append("record",new{Identity=stamp,Name="2026-10-22",Balance=exact,Small=.0000001m,Single=1.2345f,Double=1.2345678901234567});JToken decoded=null;new RecordJournal(literalsPath,"literals",0,(key,value)=>decoded=value);Check(decoded["Identity"].Type==JTokenType.String&&decoded["Identity"].Value<string>()==stamp&&decoded["Name"].Value<string>()=="2026-10-22","date-like business strings retain exact spelling and JSON string type");Check(decoded["Balance"].Value<decimal>()==exact&&decoded["Small"].Value<decimal>()==.0000001m,"decimal balances and small fractions retain exact digits");Check(decoded["Single"].Value<float>()==1.2345f&&decoded["Double"].Value<double>()==1.2345678901234567,"normal game float/double values remain compatible after typed replay");
 var numericPath=Path.Combine(root,"numeric-ranges.journal");var numeric=new RecordJournal(numericPath,"numbers",0,(key,value)=>{});var random=new Random(331);var numbers=new double[2000];for(int i=0;i<numbers.Length;i++)numbers[i]=(random.NextDouble()-.5)*Math.Pow(10,random.Next(-300,301));numbers[0]=double.Epsilon;numbers[1]=double.MaxValue;numbers[2]=-0d;numbers[3]=1.2345678901234567e-20;numeric.Append("values",numbers);JToken numericRead=null;new RecordJournal(numericPath,"numbers",0,(key,value)=>numericRead=value);var floats=numericRead.ToObject<double[]>();byte[] numericBytes=File.ReadAllBytes(numericPath);string numericJson=System.Text.Encoding.UTF8.GetString(numericBytes,8,BitConverter.ToInt32(numericBytes,0));var baseline=JObject.Parse(numericJson)["Values"]["values"].ToObject<double[]>();for(int i=0;i<numbers.Length;i++)Check(BitConverter.DoubleToInt64Bits(baseline[i])==BitConverter.DoubleToInt64Bits(floats[i]),"wide-range IEEE replay index="+i+" expected="+baseline[i].ToString("R")+" actual="+floats[i].ToString("R")+" type="+((JValue)numericRead[i]).Value.GetType().Name);
 string singlePath=Path.Combine(root,"single-ranges.journal");var single=new RecordJournal(singlePath,"singles",0,(key,value)=>{});var singles=new float[2000];for(int i=0;i<singles.Length;i++)singles[i]=(float)((random.NextDouble()-.5)*Math.Pow(10,random.Next(-44,39)));singles[0]=float.Epsilon;singles[1]=float.MaxValue;single.Append("values",singles);JToken singleRead=null;new RecordJournal(singlePath,"singles",0,(key,value)=>singleRead=value);var singleValues=singleRead.ToObject<float[]>();var singleBytes=File.ReadAllBytes(singlePath);var singleBaseline=JObject.Parse(System.Text.Encoding.UTF8.GetString(singleBytes,8,BitConverter.ToInt32(singleBytes,0)))["Values"]["values"].ToObject<float[]>();for(int i=0;i<singles.Length;i++)Check(BitConverter.ToInt32(BitConverter.GetBytes(singleValues[i]),0)==BitConverter.ToInt32(BitConverter.GetBytes(singleBaseline[i]),0),"game single-precision replay matches the existing reader bit for bit");
 string pretty=System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(literalsPath),8,BitConverter.ToInt32(File.ReadAllBytes(literalsPath),0)).Replace("{","{\r\n").Replace(",","\r\n,");string prettyPath=Path.Combine(root,"pretty.journal");RawFrame(prettyPath,pretty);decoded=null;new RecordJournal(prettyPath,"literals",0,(key,value)=>decoded=value);Check(decoded["Balance"].Value<decimal>()==exact&&decoded["Identity"].Value<string>()==stamp,"line tracking handles pretty CRLF frames and nested precise values");RawFrame(prettyPath,pretty+" {}");Reject(()=>new RecordJournal(prettyPath,"literals",0,(key,value)=>{}),"complete checksummed frame with trailing JSON still fails closed");
 Console.WriteLine("PASS: "+checks+" real-file journal recovery/bounds checks; 27-item batch="+log.Bytes+" bytes; history=100000 records");}
}
'''


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet',default='dotnet')
    args=parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='record-journal-') as directory:
        work=Path(directory)
        (work/'Program.cs').write_text(CODE.replace(' JOURNAL',(ROOT/'src/shared/RecordJournal.cs').read_text()))
        (work/'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
        dll=ROOT/'RustDedicated_Data/Managed/Newtonsoft.Json.dll'
        (work/'Test.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><NoWarn>0649</NoWarn></PropertyGroup><ItemGroup><Reference Include="Newtonsoft.Json"><HintPath>{dll}</HintPath></Reference></ItemGroup></Project>')
        subprocess.run([args.dotnet,'run','--project',str(work/'Test.csproj'),'--verbosity','quiet','--',str(work/'data')],check=True)


if __name__=='__main__':main()
