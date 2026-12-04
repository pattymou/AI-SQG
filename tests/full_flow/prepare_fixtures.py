"""Synthetic source bytes for browser uploads. Never execute the uploaded source."""
from pathlib import Path
import zipfile
ROOT=Path(__file__).resolve().parents[2]
OUT=ROOT/'artifacts/local-secrets/postgres-dev/full-flow-fixtures'
OUT.mkdir(exist_ok=True)
files={'must-fix.zip':'password = "SYNTHETIC_ONLY_NOT_A_CREDENTIAL"\n',
       'revision1.zip':'def normalize(value):\n    return value.strip()\n',
       'revision2.zip':'def normalize(value):\n    return (value or "").strip()\n',
       'revision3.zip':'def normalize(value):\n    return str(value or "").strip()\n'}
for name,source in files.items():
 with zipfile.ZipFile(OUT/name,'w',zipfile.ZIP_DEFLATED) as package:
  package.writestr('src/normalize.py',source)
  package.writestr('README.md','Synthetic browser workflow fixture; do not execute submitted source.')
with zipfile.ZipFile(OUT/'unsafe.zip','w') as package:package.writestr('../escape.py','Synthetic invalid path; never execute')
print('Synthetic source ZIPs prepared, including a rejected-path fixture; no source executed.')
