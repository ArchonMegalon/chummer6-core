"""Verify native MSTest results against the Linux selection and transferred binaries."""
import argparse
import importlib.util
import json
from pathlib import Path
import subprocess

import source_regression_platforms as platforms


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('selection', type=Path)
    parser.add_argument('original', type=Path)
    parser.add_argument('graph', type=Path)
    parser.add_argument('--results', type=Path, help='New directory for the verified Windows test files')
    args = parser.parse_args()
    selection = args.selection.read_bytes()
    plan = platforms.strict_json(selection)
    inputs = plan['inputs']
    platforms.validate_inputs(inputs)
    commit = subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip()
    tree = subprocess.check_output(['git', 'rev-parse', 'HEAD^{tree}'], text=True).strip()
    if (commit, tree) != (inputs['source_commit'], inputs['source_tree']):
        raise ValueError('Windows checkout differs from the Linux test candidate')
    graph = args.graph.resolve()
    if platforms.manifest_hash(graph, platforms.tree_files(graph)) != inputs['compiled_graph_sha256']:
        raise ValueError('Windows test binaries differ from the Linux selection')
    proof = {'assembly_sha256': platforms.digest((graph / 'Chummer.Tests.dll').read_bytes()),
             'adapter_sha256': platforms.digest((graph / 'MSTest.TestAdapter.dll').read_bytes()),
             'cases': plan['cases']}
    spec = importlib.util.spec_from_file_location('shards', Path(__file__).with_name('run-source-regressions.py'))
    shards = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(shards)
    original = args.original.read_bytes()
    result = platforms.verify_originals(inputs, plan['cases'], proof, original, shards.verify_trx)
    if args.results is not None:
        # Use the exact bytes verified above. Do not copy the worker's result directory.
        args.results.mkdir()
        (args.results / 'native-windows.trx').write_bytes(original)
        (args.results / 'windows-selection.json').write_bytes(selection)
        receipt = dict(result, source_commit=commit, source_tree=tree,
                       selection_sha256=platforms.digest(selection),
                       compiled_graph_sha256=inputs['compiled_graph_sha256'])
        (args.results / 'verification.json').write_text(
            json.dumps(receipt, sort_keys=True, indent=2) + '\n', encoding='utf-8')
    print(f"Verified {result['original_rows_verified']} original Windows rows for {commit} ({result['trx_sha256']}).")


if __name__ == '__main__':
    main()
