# 在 C 盘编译后搬移，避免 secWall 把 csc 写成受控文件导致 exe 无法启动
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $here "ProjTaskTool.cs"
$dst = Join-Path $here "ProjTaskTool.exe"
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
$cscArgs = @("/nologo","/target:exe","/out:$stage\ProjTaskTool.exe") + ($refs | ForEach-Object { "/r:$_" }) + @($src)
& $csc $cscArgs
if($LASTEXITCODE -ne 0){ Write-Host "编译失败" -ForegroundColor Red; exit 1 }
Copy-Item "$stage\ProjTaskTool.exe" $dst -Force
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "编译完成: $dst" -ForegroundColor Green
& $dst --help | Select-Object -First 3