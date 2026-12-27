@echo off
setlocal
pushd "%~dp0"
set "FX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FX%\csc.exe" set "FX=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
"%FX%\csc.exe" /nologo /codepage:65001 /unsafe+ /out:TestReview64.exe AssemblyInfo.cs AppLog.cs TallImagePolicy.cs ViewportPlan.cs LockedViewport.cs GridModes.cs GridPlan.cs FormulaEngine.cs PhotoCatalog.cs FileFilter.cs FilterHistory.cs FolderCatalog.cs CatalogChecks.cs tests\Review64Checks.cs tests\ImageBookChecks.cs tests\ZipVolumeChecks.cs tests\ComicWindowChecks.cs tests\MobiChecks.cs tests\MobiKf8Checks.cs tests\EpubChecks.cs tests\TiffChecks.cs tests\DisplayDemandChecks.cs ReadingSignals.cs AdaptiveReading.cs tests\AdaptiveChecks.cs DisplayDemand.cs tests\DisplayWindowChecks.cs tests\DisplayBudgetChecks.cs tests\DisplaySchedulerChecks.cs DisplayWindow.cs DisplayBudget.cs DisplayScheduler.cs JpegDirectionWriter.cs ImageDirectionWriter.cs HeicDirectionWriter.cs PngDirectionWriter.cs WebpDirectionWriter.cs WebpNativeDecoder.cs AvifNativeDecoder.cs BmpDirectionWriter.cs HeicContainer.cs HeicProbeCache.cs HeicPlan.cs PathAvailability.cs LoadDiagnostics.cs ResourcePolicy.cs FileStamp.cs ImageBooks.cs BookRangeStream.cs MobiReader.cs MobiKf8.cs MobiBook.cs MobiCover.cs MobiSpine.cs TiffBook.cs ComicCollection.cs ComicSpool.cs ComicWindow.cs ZipVolumeReader.cs ArchiveSource.cs EpubCatalog.cs ComicTrimDetector.cs tests\TrimChecks.cs PdfSource.cs PdfTraditional.cs PdfAnnotator.cs PdfSelectionLayout.cs PluginSources\PdfPalette.cs PhotoDates.cs ArchivePasswords.cs RenamePolicy.cs VerifiedFile.cs FileJournal.cs AnimatedPlayback.cs MangaSpreadPlan.cs StripPlan.cs WindowsIntegration.cs I18n.cs /reference:"%FX%\System.IO.Compression.dll" /reference:"%FX%\System.Security.dll" /reference:"%FX%\System.Drawing.dll" /reference:"%FX%\System.Web.Extensions.dll" /reference:"%FX%\WPF\WindowsBase.dll" /reference:"%FX%\WPF\PresentationCore.dll" /reference:"%FX%\System.Xaml.dll" /reference:SharpCompress.dll /reference:Microsoft.Bcl.AsyncInterfaces.dll
if errorlevel 1 goto failed
copy /y BlinkView.exe.config TestReview64.exe.config >nul
TestReview64.exe %*
set "RESULT=%ERRORLEVEL%"
popd
exit /b %RESULT%
:failed
popd
exit /b 1
