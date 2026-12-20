#requires -Version 5.1
param([Parameter(Mandatory)][string]$PackageFamilyName,[Parameter(Mandatory)][string]$Bin)
. "$PSScriptRoot/Guard.ps1"
$package = Get-AppxPackage -Name BlinkView.LocalPreflight
if ($package.PackageFamilyName -cne $PackageFamilyName -or $Bin -ine "$($package.InstallLocation)\BlinkView\BlinkView.exe") {
    throw 'Wrong lab identity or EXE'
}
$portable = "$work\candidate\BlinkView\BlinkView.exe"
if ((Get-FileHash -LiteralPath $Bin).Hash -cne (Get-FileHash -LiteralPath $portable).Hash) { throw 'Consent binary mismatch' }
$folder = (New-Item -ItemType Directory -Path "$work\consent-$([Guid]::NewGuid().ToString('N'))").FullName
# Use the real compiled decision paths and Google URL builder. Never create a viewer,
# display a dialog, write the clipboard, load a user module or launch a browser.
@'
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

class ConsentProbe {
    static void Check(bool ok,string claim) { if(!ok)throw new Exception(claim); }
    static void Test(string bin,string family) {
        var app=Assembly.LoadFrom(bin);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var paths=app.GetType("BlinkView.PackagePaths",true);
        var actual=(string)paths.GetProperty("FamilyName",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null,null);
        bool store=family!="portable";
        Check(actual==(store?family:""),"identity");
        var transfer=app.GetType("BlinkView.BrowserTransfer",true);
        var instance=Activator.CreateInstance(transfer,true);
        string trace="",url="",copied="",messages="";
        int accepts=0;
        bool canCopy=true;
        Action<int> reset=n=>{trace=url=copied=messages="";accepts=n;};
        Func<string,bool> confirm=msg=>{trace+="?";messages+=msg;return accepts-->0;};
        Action<string> open=s=>{trace+="O";url=s;};
        Func<string,Task<bool>> copy=s=>{trace+="C";copied=s;return Task.FromResult(canCopy);};
        Action<string> notice=s=>{trace+="N";};
        transfer.GetField("Confirm",flags).SetValue(instance,confirm);
        transfer.GetField("Open",flags).SetValue(instance,open);
        var google=Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(bin),@"plugins\google-translate\google-translate.dll"));
        var method=google.GetType("BlinkViewPlugins.Google",true).GetMethod("BuildWebUrl");
        var build=(Func<string,string,string>)Delegate.CreateDelegate(typeof(Func<string,string,string>),method);
        Func<string,string,string> extra=(lang,text)=>{trace+="P";return "https://example.invalid/";};
        Action map=()=>transfer.GetMethod("OpenMap",flags).Invoke(instance,new object[]{"0.125000, -0.125000"});
        Action<string,string,Func<string,string,string>> select=(text,id,make)=>{
            var task=(Task)transfer.GetMethod("OpenSelection",flags).Invoke(instance,new object[]{make,"ja",text,id,copy,notice});
            task.GetAwaiter().GetResult();
        };
        const string sample="Test & # ?";
        string allow=store?"?":"";
        reset(1);map();
        Check(trace==allow+"O"&&url=="https://www.google.com/maps/search/?api=1&query=0.125000,-0.125000","map allow");
        if(store)Check(messages.Contains("Google Maps")&&messages.Contains("GPS"),"map notice");
        reset(0);map();
        Check(trace==(store?"?":"O"),"map repeat");
        reset(1);select(sample,null,build);
        Check(trace==allow+"O"&&url=="https://translate.google.com/?sl=auto&tl=ja&op=translate&text=Test%20%26%20%23%20%3F","PDF allow");
        if(store)Check(messages.Contains("Google Translate")&&messages.Contains("PDF"),"translation notice");
        reset(0);select(sample,null,build);
        Check(trace==(store?"?":"O"),"PDF repeat");
        foreach(string large in new[]{new string('a',5001),new string('#',2800)}) {
            reset(0);select(large,null,build);
            Check(trace==(store?"?":"CNO"),"long cancel");
            reset(1);select(large,null,build);
            Check(trace==allow+"CNO"&&copied==large&&url=="https://translate.google.com/?sl=auto&tl=ja&op=translate","long allow");
            canCopy=false;reset(1);select(large,null,build);canCopy=true;
            Check(trace==allow+"C","copy error");
        }
        reset(0);select(sample,"lab49",extra);
        Check(trace==(store?"?":"PO"),"provider cancel");
        reset(1);select(sample,"lab49",extra);
        Check(trace==(store?"?P?":"PO"),"website cancel");
        if(store)Check(messages.Contains("lab49")&&messages.Contains("example.invalid"),"provider and website names");
        reset(2);select(sample,"lab49",extra);
        Check(trace==allow+"P"+allow+"O"&&url=="https://example.invalid/","provider allow");
        if(store) {
            reset(1);select(sample,null,extra);
            Check(trace=="P","unexpected Google destination");
        }
    }
    public static int Main(string[] args) {
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,args[1]+".txt");
        string result;
        try {Test(args[0],args[1]);result="PASS consent "+args[1]+" map PDF long clipboard extra";}
        catch(Exception e) {result="FAIL "+e;}
        File.WriteAllText(path+".tmp",result);
        File.Move(path+".tmp",path);
        return result.StartsWith("PASS")?0:1;
    }
}
'@ | Set-Content -Encoding Ascii -LiteralPath "$folder\ConsentProbe.cs"
$probe = "$folder\ConsentProbe.exe"
& "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /langversion:5 /platform:x64 "/out:$probe" "$folder\ConsentProbe.cs"
if ($LASTEXITCODE) { throw 'Compile consent probe' }
& $probe $portable portable
if ($LASTEXITCODE) { throw (Get-Content -LiteralPath "$folder\portable.txt" -Raw) }
Write-Host (Get-Content -LiteralPath "$folder\portable.txt" -Raw)
Invoke-CommandInDesktopPackage -PackageFamilyName $PackageFamilyName -AppId BlinkView -Command $probe -Args ('"'+$Bin+'" '+$PackageFamilyName)
$result = "$folder\$PackageFamilyName.txt"
for ($i=0; $i -lt 150 -and !(Test-Path -LiteralPath $result); $i++) { Start-Sleep -Milliseconds 150 }
$line = Get-Content -LiteralPath $result -Raw
if ($line -cne "PASS consent $PackageFamilyName map PDF long clipboard extra") { throw "Consent probe failed $line" }
Write-Host $line
