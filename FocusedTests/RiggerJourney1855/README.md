This extension uses the existing normal Before Run rigger UI fixture, including its
real saved runner, factory equipment restoration, account isolation and stale-read
checks. It adds actual inventory selection and Core-backed weapon/software
review/cancel coverage. It does not substitute a different runner or mutate source
catalogs for the UI journey.

Run `prepare_fixture.py <original LoadoutRevisionRefresh10819Tests.cs> <private output>`
against the pinned source identified in the script. In the existing managed
interaction compilation, replace only that source path with the private output and
add `ReviewSelection1855.cs`. Use the selected native UI assembly and its real
localization resources. The entry remains `--before-run-rigger-read-content-root
<content> <mounted.chum5> <autosoft.chum5>`.

Run the Core focused executable with `<content> --rigger-harness <actual interaction
DLL> <fixture directory>` to execute the additional source/owner negatives and full
sheet cases. Without the explicit harness arguments, the original factory/recoil
checks still run and the new normal-fixture checks are reported as skipped.

These are managed UI-to-Core checks. They do not prove an Android device launch,
process restart, signing, or publication.
