# Builds ExtraDim.exe with the C# compiler that ships with Windows.
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /platform:x64 /optimize+ "/out:$PSScriptRoot\ExtraDim.exe" `
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "$PSScriptRoot\ExtraDim.cs"
exit $LASTEXITCODE
