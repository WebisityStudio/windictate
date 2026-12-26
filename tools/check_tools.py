"""Run the offline tool tests in two processes. CI must exercise every discovered case."""

from collections import Counter
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path
import sys
import unittest


def cases(suite):
    for item in suite:
        if isinstance(item, unittest.TestSuite):
            yield from cases(item)
        else:
            yield item


def run_module(name):
    # Each module owns disposable repositories and can change its process environment.
    suite = unittest.defaultTestLoader.loadTestsFromName(name)
    ids = [test.id() for test in cases(suite)]
    result = unittest.TextTestRunner().run(suite)
    if result.skipped or not result.wasSuccessful() or result.testsRun != len(ids):
        raise RuntimeError(f"{name} failed or skipped checks")
    return ids


def main():
    sys.path.insert(0, str(Path(__file__).resolve().parent / "tests"))
    loader = unittest.TestLoader()
    suite = loader.discover("tools/tests")
    tests = list(cases(suite))
    if loader.errors or not tests:
        raise RuntimeError(loader.errors or "No tool tests discovered")
    # Start the compiler-heavy ReleaseKit fixture first. Keep other modules discoverable.
    modules = {type(test).__module__ for test in tests}
    minimum = {"test_package": 15, "test_preflight": 14, "test_releasekit": 14, "test_review": 15}
    counts = Counter(type(test).__module__ for test in tests)
    if any(counts[m] < n for m, n in minimum.items()):
        raise RuntimeError(f"Incomplete tool test discovery: {counts}")
    order = sorted(modules, key=lambda m: (m != "test_releasekit", m))
    with ProcessPoolExecutor(max_workers=2) as pool:
        actual = [test for group in pool.map(run_module, order) for test in group]
    if sorted(actual) != sorted(test.id() for test in tests):
        raise RuntimeError("Worker test inventory differs from discovery")
    print(f"Passed all {len(actual)} tool tests across {len(modules)} modules")


if __name__ == "__main__":
    main()
