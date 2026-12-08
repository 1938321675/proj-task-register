# 在 C 盘编译后搬移，避免 secWall 把 csc 写成受控文件导致 exe 无法启动
# 用法: build.ps1 [源文件名(不含扩展名)]，缺省编译 ProjTaskTool
param([string]$Name = "ProjTaskTool")

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $here "$Name.cs"
$dst = Join-Path $here "$Name.exe"
if(-not(Test-Path $src)){ Write-Host "找不到源文件: $src" -ForegroundColor Red; exit 1 }

$stage = "C:\Windows\TEMP\projtool-stage"
if(-not(Test-Path $stage)){ New-Item -ItemType Directory -Path $stage -Force | Out-Null }
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$ra = 'C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
# 描述是 WPF RichTextBox 生成的 RTF，必须引用这四个 WPF 程序集，否则报 CS0234/CS0246
$refs = @(
  "$ra\PresentationCore.dll","$ra\PresentationFramework.dll","$ra\WindowsBase.dll","$ra\System.Xaml.dll",
  'System.dll','System.Core.dll','System.Xml.dll','System.Data.dll',
  'D:\Proj\MySql.Data.dll','D:\Proj\BLL.dll','D:\Proj\Core.dll','D:\Proj\GSDatabaseMYSQL.dll',
  'D:\Proj\IGSDatabaseIDatabase.dll','D:\Proj\Dapper.dll','D:\Proj\Utility.dll','D:\Proj\log4net.dll')

# 必须逐项作为独立参数传入；拼成一整串会被 csc 当成单个文件名而报 CS2021
$cscArgs = @("/nologo","/target:exe","/out:$stage\$Name.exe") + ($refs | ForEach-Object { "/r:$_" }) + @($src)
& $csc $cscArgs
if($LASTEXITCODE -ne 0){ Write-Host "编译失败" -ForegroundColor Red; exit 1 }
Copy-Item "$stage\$Name.exe" $dst -Force
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "编译完成: $dst" -ForegroundColor Green
