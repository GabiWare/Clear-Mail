# Reconstruit "Clear Mail.exe" avec le compilateur fourni par Windows. Option -Tests : lance aussi les tests.
param([switch]$Tests)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$src = 'Version', 'Imap', 'Outlook', 'Mime', 'Classifier', 'Accounts', 'Session', 'Auto', 'Confiance', 'Rapport', 'Engine', 'Messagerie', 'Dossiers', 'Demo' | ForEach-Object { "$PSScriptRoot\$_.cs" }
$libs = '/r:System.Web.Extensions.dll', '/r:System.Net.Http.dll', '/r:System.Security.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Core.dll', '/r:System.IO.Compression.dll', '/r:Microsoft.CSharp.dll'
$opts = '/nologo', '/codepage:65001', '/optimize+', '/platform:anycpu', '/warn:3'
if ($Tests) {
    $exe = Join-Path $env:TEMP "trimail-tests-$PID.exe"
    & "$fw\csc.exe" $opts $libs /r:System.Xml.Linq.dll /target:exe "/out:$exe" $src "$root\tests\Tests.cs"
    if ($LASTEXITCODE) { exit 1 }
    # Les parties sont independantes : on les lance en meme temps.
    $runs = foreach ($part in 'base', 'grosses', 'auto', 'volume', 'courrier') {
        $log = "$exe.$part.txt"
        $p = Start-Process $exe $part -RedirectStandardOutput $log -WindowStyle Hidden -PassThru
        $null = $p.Handle; [pscustomobject]@{ P = $p; Log = $log }
    }
    $code = 0
    foreach ($r in $runs) { $r.P.WaitForExit(); $code += [Math]::Abs($r.P.ExitCode); Get-Content $r.Log | Where-Object { $_ -match 'ECHEC|reussis| ms$|Exception' }; Remove-Item $r.Log }
    Remove-Item $exe
    if ($code) { exit $code }
}
& "$fw\csc.exe" $opts $libs /target:winexe "/out:$root\Clear Mail.exe" "/win32icon:$PSScriptRoot\trimail.ico" "/win32manifest:$PSScriptRoot\clearmail.manifest" "/resource:$PSScriptRoot\Interface.xaml,Interface.xaml" "/resource:$PSScriptRoot\trimail.ico,trimail.ico" "/resource:$PSScriptRoot\Guide.txt,Guide.txt" "/resource:$PSScriptRoot\Nouveautes.txt,Nouveautes.txt" /r:System.Xaml.dll "/r:$fw\WPF\WindowsBase.dll" "/r:$fw\WPF\PresentationCore.dll" "/r:$fw\WPF\PresentationFramework.dll" $src "$PSScriptRoot\Envelopes.cs" "$PSScriptRoot\Marks.cs" "$PSScriptRoot\Courrier.cs" "$PSScriptRoot\Menus.cs" "$PSScriptRoot\Guide.cs" "$PSScriptRoot\Visages.cs" "$PSScriptRoot\Nouveautes.cs" "$PSScriptRoot\Interface.cs"
if ($LASTEXITCODE) { exit 1 }
'Clear Mail.exe est pret.'
