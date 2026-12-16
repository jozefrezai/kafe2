param([Parameter(Mandatory)][string]$PublishRoot)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $PublishRoot).Path
$src=Join-Path (Split-Path -Parent $PSScriptRoot) 'deploy\preview'
$target=Join-Path $root 'wwwroot'
if(!(Test-Path -LiteralPath (Join-Path $root 'web.config') -PathType Leaf) -or
   !(Test-Path -LiteralPath (Join-Path $target 'index.html') -PathType Leaf)){
 throw 'Expected an existing KAFE2 ASP.NET publish directory.'
}
foreach($file in @('index.html','hosted-preview.css','hosted-preview.js')){
 Copy-Item -LiteralPath (Join-Path $src $file) -Destination (Join-Path $target $file) -Force
}
# The public hosted build deliberately uses a different, anonymous demonstration entry page.
# Avoid carrying a locally precompressed index into a fresh publish package.
foreach($stale in @('index.html.br','index.html.gz')){
 $path=Join-Path $target $stale
 if(Test-Path -LiteralPath $path -PathType Leaf){Remove-Item -LiteralPath $path}
}
