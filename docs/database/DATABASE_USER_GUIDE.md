# HENU ERP — Database User Guide

## Accessing Settings → Database
Open **Admin / Settings → Database Management** from the left navigation sidebar in HENU ERP.

## Key Tasks
1. **View Health & Storage (`1. Database Overview`):** Check your active data folder, total societies, total financial years, DB/attachment/backup sizes, free disk space, last backup, and encryption status.
2. **Browse Data Safely (`3. Database Explorer`):** Navigate `Society → Financial Year → Module → Submodule` to inspect database sizes and backup eligibility without risking accidental edits.
3. **Create a Society or Financial Year (`4. Society Management` & `5. Financial-Year DBs`):** Register a new society (`society.sqlite`) or initialize a new financial year (`FY_YYYY_YY.sqlite`) and switch active context cleanly.
4. **Create a Backup (`6. Backup Manager` & `7. Custom Backup`):**
   - Click **Create Full System Backup** for a complete verified `.zip` snapshot.
   - Or use **Custom Backup** to back up specific societies, years, or modules—click **Analyze Dependencies** first to see required dependencies.
5. **Restore Safely (`8. Restore Manager`):**
   - Select your `.zip` (or `.henuenc`) file and scope.
   - Click **1. Preview & Validate** to inspect the manifest, checksums, and staged integrity results.
   - Only after reviewing the preview, click **2. Confirm & Commit Restore** (a pre-restore safety backup is created automatically first).
