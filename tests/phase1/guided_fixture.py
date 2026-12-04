"""Explicit synthetic fixture setup for the new Gate1 prerequisites; assertions stay intact."""
from pathlib import Path
import runpy
def prepare_fixture(browser,project,intake,selected=None):
    module=runpy.run_path(str(Path(__file__).resolve().parents[1]/'guided_design/verify_flow.py'),run_name='guided_fixture_setup')
    return module['prepare'](browser,project,intake,selected)
