@echo off
setlocal
cd /d "%~dp0"
set "FX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FX%\csc.exe" set "FX=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
"%FX%\csc.exe" /nologo /langversion:5 /codepage:65001 /target:library /out:plugins\pdf-fonts\pdf-fonts.dll /reference:"%FX%\WPF\WindowsBase.dll" /reference:"%FX%\WPF\PresentationCore.dll" PluginSources\PdfFonts.cs
if errorlevel 1 exit /b 1
"%FX%\csc.exe" /nologo /langversion:5 /codepage:65001 /target:library /out:plugins\pdf-text\pdf-text.dll PluginSources\PdfText.cs
if errorlevel 1 exit /b 1
"%FX%\csc.exe" /nologo /langversion:5 /codepage:65001 /target:library /out:plugins\google-translate\google-translate.dll /reference:"%FX%\System.Web.Extensions.dll" PluginSources\GoogleTranslate.cs
if errorlevel 1 exit /b 1
"%FX%\csc.exe" /nologo /langversion:5 /codepage:65001 /target:library /unsafe+ /out:plugins\pdf-colors\pdf-colors.dll PluginSources\PdfPalette.cs
if errorlevel 1 exit /b 1
"%FX%\csc.exe" /nologo /langversion:5 /codepage:65001 /target:library /optimize+ /unsafe+ /out:plugins\detail-view\detail-view.dll /reference:"%FX%\WPF\WindowsBase.dll" /reference:"%FX%\WPF\PresentationCore.dll" PluginSources\DetailView.cs PluginSources\DetailFilters.cs PluginSources\DetailVariants.cs
if errorlevel 1 exit /b 1
"%FX%\csc.exe" /nologo /langversion:5 /codepage:65001 /target:library /optimize+ /out:plugins\photo-info\photo-info.dll /reference:"%FX%\WPF\WindowsBase.dll" /reference:"%FX%\WPF\PresentationCore.dll" /reference:"%FX%\System.Xaml.dll" PluginSources\PhotoInfo.cs
exit /b %ERRORLEVEL%
