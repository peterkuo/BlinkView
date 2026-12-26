# Developer tool. Both compiled shader streams are embedded as source so that
# neither the Windows SDK nor a runtime shader compiler is needed to build.
param([switch]$Check)
$ErrorActionPreference='Stop'
$root=Join-Path $PSScriptRoot '..\..\BlinkView'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CompileComicShader {
    [DllImport("d3dcompiler_47.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
    static extern int D3DCompile(byte[] bytes,IntPtr size,string name,IntPtr defines,IntPtr includes,string entry,
        string target,uint flags,uint other,out IntPtr code,out IntPtr message);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr Get(IntPtr obj);
    static byte[] Copy(IntPtr blob) {
        var vt=Marshal.ReadIntPtr(blob);
        var address=(Get)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt,3*IntPtr.Size),typeof(Get));
        var length=(Get)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt,4*IntPtr.Size),typeof(Get));
        var data=new byte[length(blob).ToInt32()];
        Marshal.Copy(address(blob),data,0,data.Length);
        return data;
    }
    public static string Build(byte[] bytes,string filename,string target) {
        IntPtr shader,info;
        int hr=D3DCompile(bytes,new IntPtr(bytes.Length),filename,IntPtr.Zero,IntPtr.Zero,
            "main",target,1<<15,0,out shader,out info);
        try {
            if(hr<0)throw new Exception(info!=IntPtr.Zero?System.Text.Encoding.UTF8.GetString(Copy(info)):"compile error");
            return Convert.ToBase64String(Copy(shader));
        } finally {
            if(info!=IntPtr.Zero)Marshal.Release(info);
            if(shader!=IntPtr.Zero)Marshal.Release(shader);
        }
    }
}
'@
$path=Join-Path $root 'ComicClarityShader.cs'
$text="// Generated from ComicClarity.hlsl, ComicDetail.hlsl, ComicRebuild.hlsl and PhotoInspect.hlsl by tools/ImageBooks/CompileClarity.ps1.`r`nnamespace BlinkView {`r`n    static class ComicClarityShader {`r`n"
$entries=@(
    @{File='ComicClarity.hlsl';Profile='ps_2_0';Field='Code'},
    @{File='ComicDetail.hlsl';Profile='ps_3_0';Field='DetailCode'},
    @{File='ComicRebuild.hlsl';Profile='ps_3_0';Field='RebuildCode'},
    @{File='PhotoInspect.hlsl';Profile='ps_2_0';Field='InspectCode'}
)
foreach($entry in $entries) {
    $source=$entry.File
    $profile=$entry.Profile
    $field=$entry.Field
    $shader=[CompileComicShader]::Build([IO.File]::ReadAllBytes((Join-Path $root $source)),$source,$profile)
    $text+="        internal const string $field =`r`n"
    $parts=for($p=0;$p -lt $shader.Length;$p+=100){'            "'+$shader.Substring($p,[Math]::Min(100,$shader.Length-$p))+'"'}
    $text+=($parts -join " +`r`n")+";`r`n"
    Write-Output "Compiled $source ($profile, $($shader.Length) base64 characters)"
}
$text+="    }`r`n}`r`n"
if($Check) {
    if([IO.File]::ReadAllText($path).Replace("`r","") -cne $text.Replace("`r","")){throw 'Outdated shader'}
} else { [IO.File]::WriteAllText($path,$text) }
