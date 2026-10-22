#!/usr/bin/env python3
"""Exercise deferred AI readiness through the production formation queue and real journal.

The shared fixture includes four-tier composition, no announcement before native Start,
exactly-once setup, stale/closed/cancelled contexts, dependency/entity loss, monotonic
wait bounds, and native return reentry. Keeping the complete pipeline prevents an
isolated CompleteFormation double from bypassing the queue's ordering guarantees.
"""
import argparse
import importlib.util
from pathlib import Path

if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', default='dotnet')
    spec = importlib.util.spec_from_file_location('train_deployment', Path(__file__).with_name('test-armored-train-deployment.py'))
    suite = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(suite)
    suite.run(parser.parse_args().dotnet)
