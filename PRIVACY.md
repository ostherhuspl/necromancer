# Necromancer privacy

Necromancer performs its analysis on the device. It has no account, advertising, analytics, crash-report uploads, or in-app capture uploads. The Windows build does not download tools at runtime. The optional Open web analyzer button opens the project's browser page. Network requests to load that page are handled by your browser and hosting provider. Analysis of CSV files in the browser runs locally.

## What a capture contains

A hardware capture records timestamps, system and collector resource usage, hardware model names, Windows GPU adapter LUIDs and available GPU counters. A report can include the names and private memory usage of up to five processes from the most recent memory snapshot. The game picker uses open-window titles to display local choices and does not save the titles in reports. A frame capture uses Windows ETW and the bundled PresentMon console, filtered to your chosen process ID. Reports can include the game name, process ID, start time, the workload label, frame timestamps and durations. Capture excludes PresentMon input tracking. The standalone app stages the bundled console in a temporary directory when you start a frame capture, verifies its release hash and removes the temporary executable when finished. An interrupted app or OS can leave a temporary copy. Hardware CSVs, adapter CSVs, processed frame CSVs, reports and benchmark data are saved in your local app data by default or in a folder you choose with Save location. PresentMon writes a temporary raw CSV there, which the app removes after normal completion or cancellation. If the app or computer crashes, a raw CSV may remain in that folder.

## Repair journals

A repair requires an explicit confirmation. Its recovery file records the original and requested values, consent timestamp, state and, for priority repairs, the selected process name, ID and start time. These files are stored under `Necromancer\Recovery` in the current user's local application data. Windows may virtualize this location for MSIX. Restore an active repair before removing its journal. The app can offer a separate repeat capture with Windows administrator approval if the frame trace was denied. It does not change ETW permissions or group membership, install drivers, or modify security settings.

## Retention and disclosure

The app does not automatically delete exported captures or the current recovery journal for each repair type. Delete capture folders to remove the files you no longer need. A benchmark comparison can be saved separately at a location of your choosing. Review or redact exports before sharing them, especially if you chose a cloud-synced or shared folder. Windows and Microsoft Store services are subject to their own privacy policies.

Project support and privacy questions can be raised through the repository's issue tracker. Share sensitive captures only through a channel you intentionally choose.

[Project issue tracker](https://github.com/ostherhuspl/necromancer/issues)
