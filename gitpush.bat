@echo off
setlocal enabledelayedexpansion
cd /d "%~dp0"

echo ==================================================
echo   NPCPathSystem - Git Push Helper
echo ==================================================
echo.

REM --- preflight checks ---
where git >nul 2>&1
if errorlevel 1 (
    echo [ERROR] git is not installed or not in PATH.
    goto :fail
)

git rev-parse --is-inside-work-tree >nul 2>&1
if errorlevel 1 (
    echo [ERROR] This is not a git repository.
    goto :fail
)

git remote get-url origin >nul 2>&1
if errorlevel 1 (
    echo [ERROR] No remote "origin" is configured.
    goto :fail
)

REM --- stage all local changes ---
echo [1/3] Staging all local changes...
git add -A
if errorlevel 1 goto :fail

REM --- check if anything was actually changed ---
git diff --cached --quiet
if errorlevel 1 (
    echo [2/3] Changes detected, committing...
    set "MSG=%~1"
    if "!MSG!"=="" (
        for /f %%i in ('powershell -NoProfile -Command "Get-Date -Format yyyyMMdd-HHmmss"') do set "MSG=Auto commit %%i"
    )
    git commit -m "!MSG!"
    if errorlevel 1 goto :fail

    echo [3/3] Pushing to origin/main...
    git push origin main
    if errorlevel 1 (
        echo [HINT] If push was rejected - non-fast-forward:
        echo        run:  git pull --rebase origin main
        echo        then run this script again.
        goto :fail
    )
) else (
    echo [INFO] No changes to commit. Working tree is clean.
    echo        Nothing to push. Exiting.
    goto :done
)

echo.
echo ==================================================
echo   SUCCESS - all local changes pushed to origin/main
echo ==================================================
goto :done

:fail
echo.
echo   [FAILED] See error message above. Fix it and try again.
pause
exit /b 1

:done
pause
exit /b 0
