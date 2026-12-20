# Offline transformation. Real identifiers belong only in an untracked, private workspace.
function Set-BlinkStoreIdentity([xml]$Document,[hashtable]$Product) {
    $lab = $env:GITHUB_ACTIONS -eq 'true'
    if ($lab) {
        if ($Product.Name -cne 'BlinkView.Rehearsal' -or $Product.Publisher -cne 'CN=BlinkView Local Preflight' -or
            $Product.PublisherDisplayName -cne 'Offline Test' -or $Product.Family -cne 'BlinkView.Rehearsal_z37z5j661cxbj') {
            throw 'Only the synthetic identity may enter the public lab'
        }
    } elseif ($env:CI -or $Product.Name -match 'LocalPreflight|Rehearsal' -or
        $Product.Publisher -notmatch '^CN=[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$') {
        throw 'Use the reserved Product identity on a private offline machine'
    }
    if ($Product.Name -cnotmatch '^[a-zA-Z0-9.-]{3,50}$' -or !$Product.PublisherDisplayName -or
        $Product.PublisherDisplayName.Length -gt 256 -or $Product.PublisherDisplayName -match '[\x00-\x1f]' -or
        $Product.PublisherDisplayName -cne $Product.PublisherDisplayName.Trim() -or
        $Product.Family -cnotmatch '^[a-zA-Z0-9.-]{3,50}_[0-9a-z]{13}$' -or $Product.Count -ne 4) {
        throw 'Incomplete package identity'
    }
    if (!('BlinkStoreIdentity' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class BlinkStoreIdentity {
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct PackageId {
        public UInt32 reserved, architecture;
        public UInt64 version;
        public string name, publisher, resource, publisherId;
    }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int PackageFamilyNameFromId(ref PackageId id, ref uint length, StringBuilder result);
    public static string GetFamily(string name, string publisher) {
        var id=new PackageId { name=name,publisher=publisher,architecture=9,resource="" };
        uint length=128;
        var result=new StringBuilder((int)length);
        int rc=PackageFamilyNameFromId(ref id,ref length,result);
        if(rc!=0) throw new System.ComponentModel.Win32Exception(rc);
        return result.ToString();
    }
}
'@
    }
    if ([BlinkStoreIdentity]::GetFamily($Product.Name,$Product.Publisher) -cne $Product.Family) {throw 'Package family differs from Product identity'}
    $package=$Document.Package
    if ($package.Identity.Name -cne 'BlinkView.LocalPreflight' -or
        $package.Identity.Publisher -cne 'CN=BlinkView Local Preflight' -or
        $package.Identity.Version -cne '1.0.1449.0' -or $package.Properties.DisplayName -cne 'BlinkView' -or
        $package.Applications.Application.VisualElements.DisplayName -cne 'BlinkView' -or
        $package.Properties.PublisherDisplayName -cne 'BlinkView Local Preflight' -or
        ($package.Resources.Resource.Language -join ',') -cne 'en-US,zh-TW' -or
        $package.Applications.Application.Extensions.Extension.Count -lt 4 -or
        $package.Capabilities.ChildNodes.Count -ne 1) {throw 'Rehearsal layout changed'}
    $package.Identity.SetAttribute('Name',$Product.Name)
    $package.Identity.SetAttribute('Publisher',$Product.Publisher)
    $package.Properties.PublisherDisplayName = $Product.PublisherDisplayName
    if (!$lab -and $Document.OuterXml -match 'Local ?Preflight|Rehearsal|Offline Test') {throw 'Unreplaced testing label'}
}
