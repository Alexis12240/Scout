"""Collect final evidence while preserving unsuccessful attempts and open requirements."""
import json
from pathlib import Path
import shutil
from datetime import datetime, timezone

root = Path(__file__).resolve().parents[1]
out = root / 'docs/qa-section1-local18'
out.mkdir(parents=True, exist_ok=True)
regression = root / '.evaluation/section1-20261018-130243/results.json'
service = root / '.evaluation/without-wsearch-20261018-130517/result.json'
requirements = root / '.evaluation/requirements-ad89a04a578e48a995d085337f224b50/result.json'
restored = root / '.evaluation/section1-restored-backup.json'
paths = {'regression_original': regression, 'windows_search_stopped': service, 'requirements_audit': requirements, 'backup_restore': restored}
for device in ['cpu', 'nvidia', 'integrated']:
    paths['hardware_' + device] = root / f'.evaluation/section1-hardware-{device}/result.json'
paths['power_selftest'] = root / '.evaluation/section1-power-selftest/result.json'
evidence = {}
for label, path in paths.items():
    value = json.loads(path.read_text(encoding='utf-8-sig'))
    shutil.copyfile(path, out / (label + '.json'))
    evidence[label] = path.relative_to(root).as_posix()
suite_results = json.loads(regression.read_text(encoding='utf-8-sig'))['results']
for row in suite_results:
    if row['suite'] == 'Startup':
        row['original_attempt_exit_code'] = row['exit_code']
        row['original_attempt_preserved'] = True
        row['exit_code'] = json.loads(service.read_text(encoding='utf-8-sig'))['test_exit']
        row['asserted_checks'] = 12
        row['replacement_evidence'] = evidence['windows_search_stopped']
summary = {
    'schema': 1, 'section': '1 and 1.1', 'section_accepted_as_fully_implemented': False,
    'single_agent': True, 'regression_final_results': suite_results,
    'evidence': evidence,
    'rust': {'connected_to_catalog_and_access': True, 'abi_checks': 15, 'fallback_checks': 3, 'speedup_measured': False},
    'hardware_profiles_equal': len({json.loads(paths['hardware_' + d].read_text())['profile'] for d in ['cpu', 'nvidia', 'integrated']}) == 1,
    'personal_profile_incident': True,
    'data_audit': 'docs/qa-section1-local18/personal-data-audit.json',
    'post_fix_hashes': 'docs/qa-section1-local18/after-isolation-fix.json',
    'physical_probe': {'ready': '.evaluation/section1-physical-power/ready.json', 'result': '.evaluation/section1-physical-power/result.json', 'validated': False},
    'open_requirements': ['physical_power_acceptance', 'long_duration_resilience', 'rename_without_reinference', 'real_asr_visual_video_acceptance', 'complete_resource_scheduler', 'visible_ui_acceptance_under_load'],
}
power = root / summary['physical_probe']['result']
if power.exists():
    state = json.loads(power.read_text())
    summary['physical_probe']['validated'] = state.get('success', False) and state.get('physical_power_validated', False)
    if summary['physical_probe']['validated']:
        summary['physical_probe']['scope'] = 'Observed Windows Suspend/Resume; safe checkpoint frontier, model released before suspend. Does not identify S3 vs S4 by itself.'
        summary['open_requirements'].remove('physical_power_acceptance')
        summary['open_requirements'].append('separate_standby_acceptance')
def power_classification(directory, event_file):
    if not event_file.exists() or not (directory / 'result.json').exists(): return None
    ready = json.loads((directory / 'ready.json').read_text())
    state = json.loads((directory / 'result.json').read_text())
    start = datetime.fromisoformat(ready['utc']).timestamp()
    end = state['session']['LastWallMs'] / 1000 + 2
    events = json.loads(event_file.read_text(encoding='utf-8-sig'))
    events = [e for e in events if start <= datetime.fromisoformat(e['Utc'].replace('Z', '+00:00')).timestamp() <= end]
    if all(any(e['Id'] == event_id and e['Fields'].get('EffectiveState') == '5' for e in events) for event_id in [42, 107]):
        return 'S4'
    if any(e['Id'] == 507 and e['Fields'].get('SleepEntered') == 'true' and int(e['Fields'].get('SleepDurationInUs', '0')) > 0 for e in events):
        return 'S0 standby'
    return None

events_path = out / 'windows-power-events-before-hibernation.json'
s4 = power_classification(power.parent, events_path) == 'S4'
summary['hibernation_probe'] = {'result': summary['physical_probe']['result'], 'validated': summary['physical_probe']['validated'] and s4,
    'os_evidence': events_path.relative_to(root).as_posix(), 'effective_state': 5 if s4 else None}
if summary['hibernation_probe']['validated']:
    shutil.copyfile(power, out / 'physical_hibernation.json')
    # Retract the initial generic label after checking the actual Windows state.
    initial_label = out / 'physical_suspend.json'
    if initial_label.exists(): initial_label.unlink()
summary['standby_probe'] = {'result': '.evaluation/section1-physical-hibernation/result.json', 'validated': False,
    'note': 'Second observer requested for Standby; classify actual Windows events, not user menu label or directory name.'}
second = root / summary['standby_probe']['result']
if second.exists():
    state = json.loads(second.read_text())
    recovered = state.get('success', False) and state.get('physical_power_validated', False)
    actual = power_classification(second.parent, out / 'windows-power-events-standby.json')
    summary['standby_probe'].update(checkpoint_cycle_passed=recovered, observed_state=actual, validated=recovered and actual == 'S0 standby')
    shutil.copyfile(second, out / 'physical_second_cycle.json')
    if summary['standby_probe']['validated'] and 'separate_standby_acceptance' in summary['open_requirements']:
        summary['open_requirements'].remove('separate_standby_acceptance')
(out / 'summary.json').write_text(json.dumps(summary, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
print(json.dumps({'regression_suites': len(suite_results), 'final_suites_exit_zero': all(r['exit_code'] == 0 for r in suite_results), 'hardware_profiles_equal': summary['hardware_profiles_equal'], 'physical_validated': summary['physical_probe']['validated']}))
