@echo off
setlocal
python "%~dp0export-pdf.py" %*
exit /b %ERRORLEVEL%
