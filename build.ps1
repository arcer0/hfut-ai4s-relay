#Requires -Version 7.0
param(
    [string]$NodeExe,
    [string]$WsDir,
    [switch]$SkipTests
)
$ErrorActionPreference='Stop'
if(!$IsWindows){throw 'This build requires Windows x64.'}
if(!$NodeExe){$NodeExe=(Get-Command node.exe -CommandType Application).Source}
if(!$WsDir){$WsDir=Join-Path $PSScriptRoot 'runtime\node_modules\ws'}
$version=& $NodeExe -p 'process.version+" "+process.arch'
if ($version -ne 'v24.19.0 x64') {throw 'Use Node.js 24.19.0 x64 to match the runtime and license.'}
if ((Get-Content -LiteralPath "$WsDir\package.json" -Raw|ConvertFrom-Json).version -ne '8.23.4'){
    throw 'Run npm ci --ignore-scripts --prefix runtime first.'
}
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)){throw 'Missing .NET Framework x64 compiler.'}
$build=Join-Path $PSScriptRoot ('build\'+[Guid]::NewGuid().ToString('N'))
$dist=Join-Path $PSScriptRoot 'dist'
$stage=Join-Path $build 'AI4S'
$rt=Join-Path $stage 'runtime'
$modules=Join-Path $rt 'node_modules\ws'
foreach($dir in @($dist,"$stage\edge","$modules\lib")){[void][IO.Directory]::CreateDirectory($dir)}
foreach($item in @('open.js','bridge.js','manifest.json')){
    Copy-Item -LiteralPath "$PSScriptRoot\edge\$item" -Destination "$stage\edge"
}
foreach($item in @('index.js','complete-stream.js','hfut.ico','LICENSE-node')){
    Copy-Item -LiteralPath "$PSScriptRoot\runtime\$item" -Destination $rt
}
foreach($item in @('index.js','package.json','LICENSE')){
    Copy-Item -LiteralPath "$WsDir\$item" -Destination $modules
}
Get-ChildItem -LiteralPath "$WsDir\lib" -File -Filter '*.js' | Copy-Item -Destination "$modules\lib"
Copy-Item -LiteralPath $NodeExe -Destination "$rt\node.exe"
& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/win32icon:$rt\hfut.ico" "/out:$stage\AI4S.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll "$PSScriptRoot\src\RelayStatus.cs" "$PSScriptRoot\src\TrayCard.cs" "$PSScriptRoot\src\Portable.cs"
if($LASTEXITCODE -ne 0){throw 'Build failed.'}
$ver=(Get-Content -LiteralPath "$PSScriptRoot\runtime\package.json" -Raw|ConvertFrom-Json).version
$ext=(Get-Content -LiteralPath "$stage\edge\manifest.json" -Raw|ConvertFrom-Json).version
$exe=(Get-Item -LiteralPath "$stage\AI4S.exe").VersionInfo
if($ext -ne $ver -or $exe.ProductVersion -ne $ver -or $exe.FileVersion -ne $ver){
    throw 'Version mismatch between the tray app, extension and relay.'
}
if(!$SkipTests){
    $test=Join-Path $build 'test'
    Copy-Item -LiteralPath $stage -Destination $test -Recurse
    Copy-Item -LiteralPath "$PSScriptRoot\tests\relay.js" -Destination "$test\relay.js"
    $oldTmp=$env:TEMP
    $oldTmp2=$env:TMP
    Push-Location -LiteralPath $test
    try{
        $env:TEMP=$test;$env:TMP=$test
        $p=Start-Process -FilePath "$test\AI4S.exe" -ArgumentList '--self-test' -WorkingDirectory $test -WindowStyle Hidden -Wait -PassThru
        if($p.ExitCode -ne 0){throw 'Tray test failed.'}
        & "$test\runtime\node.exe" relay.js
        if($LASTEXITCODE -ne 0){throw 'Relay test failed.'}
    }finally{$env:TEMP=$oldTmp;$env:TMP=$oldTmp2;Pop-Location}
}
if(Test-Path -LiteralPath "$stage\edge\pair.js"){throw 'Refusing to package a paired extension.'}
$name='hfut-ai4s-relay-windows-x64.zip'
$file=Join-Path $build $name
[IO.Compression.ZipFile]::CreateFromDirectory($stage,$file,[IO.Compression.CompressionLevel]::Optimal,$true)
Copy-Item -LiteralPath $file -Destination $dist -Force
$hash=(Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash.ToLowerInvariant()
"$hash  $name"|Set-Content -LiteralPath "$dist\SHA256SUMS" -Encoding ascii
Get-Item -LiteralPath "$dist\$name"
