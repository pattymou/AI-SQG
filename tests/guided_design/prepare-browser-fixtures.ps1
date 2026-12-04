$ErrorActionPreference='Stop'
Set-Location (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
# Dedicated synthetic fixtures only; never imports or executes a user's project.
@'
from pathlib import Path
import runpy
m=runpy.run_path('tests/guided_design/verify_flow.py',run_name='synthetic_fixtures')
p=Path('artifacts/local-secrets/postgres-dev/guided-fixtures');p.mkdir(exist_ok=True)
(p/'requirement.pdf').write_bytes(m['pdf']('PDF actual text: authorized knowledge source and version'))
(p/'requirement.docx').write_bytes(m['docx']())
(p/'flowchart.pdf').write_bytes(m['pdf']())
'@ | python -X utf8 -
if($LASTEXITCODE -ne 0){throw 'Synthetic fixture preparation failed.'}
Add-Type -AssemblyName System.Drawing
$image=New-Object System.Drawing.Bitmap 640,220
$graphics=[System.Drawing.Graphics]::FromImage($image)
$pen=New-Object System.Drawing.Pen ([System.Drawing.Color]::Black),2
$font=New-Object System.Drawing.Font 'Arial',14
try{
    $graphics.Clear([System.Drawing.Color]::White)
    foreach($x in @(20,240,460)){$graphics.DrawRectangle($pen,$x,60,150,80)}
    $graphics.DrawString('Upload',$font,[System.Drawing.Brushes]::Black,50,85)
    $graphics.DrawString('Validate',$font,[System.Drawing.Brushes]::Black,265,85)
    $graphics.DrawString('Result',$font,[System.Drawing.Brushes]::Black,495,85)
    $graphics.DrawLine($pen,170,100,240,100);$graphics.DrawLine($pen,390,100,460,100)
    $image.Save((Join-Path (Get-Location) 'artifacts/local-secrets/postgres-dev/guided-fixtures/ui.png'),[System.Drawing.Imaging.ImageFormat]::Png)
}finally{$graphics.Dispose();$image.Dispose();$pen.Dispose();$font.Dispose()}
Write-Output 'Synthetic PDF, DOCX and diagram fixtures ready; no company documents used.'
