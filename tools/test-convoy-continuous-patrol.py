#!/usr/bin/env python3
"""Current patrol regression entry point. The removed world-pair scan is not the production movement path.
Executes actual FixedUpdate driver and contact ownership handlers in the replacement suite.
"""
from pathlib import Path
import runpy
runpy.run_path(str(Path(__file__).with_name("test-convoy-fixed-driver.py")), run_name="__main__")
print("PASS: continuous patrol uses the fixed-driver suite above; do not count this alias as additional tests")
