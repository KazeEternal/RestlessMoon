@echo off
rem RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
rem SPDX-License-Identifier: AGPL-3.0-or-later
rem See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).
rem Runs RestlessMoon in this window. Close the window (or Ctrl+C) to stop it.
cd /d "%~dp0app"
RestlessMoon.Server.exe --data-dir "%~dp0data" %*
pause
