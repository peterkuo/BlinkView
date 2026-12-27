@echo off
setlocal
if not "%~2"=="" if /I not "%~2"=="--pmv2" goto usage
if /I "%~2"=="--pmv2" if "%~1"=="" goto usage
if /I "%~1"=="--pmv2" goto usage
set "OUT=%~dp0."
if not "%~1"=="" set "OUT=%~f1"
if not exist "%OUT%\." mkdir "%OUT%"
if not exist "%OUT%\." exit /b 1
pushd "%~dp0" || exit /b 1
set "FX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FX%\csc.exe" set "FX=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
if not exist "%FX%\csc.exe" goto missing
set "WPF=%FX%\WPF"
if not exist "%WPF%\PresentationFramework.dll" goto missing
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0Restore-Nvidia.ps1"
if errorlevel 1 goto failed
set "BRAND_ICON="
if exist "Assets\Branding\BlinkView.ico" set "BRAND_ICON=/win32icon:Assets\Branding\BlinkView.ico"
if /I "%~2"=="--pmv2" (
  powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0Build-Pmv2.ps1"
  if errorlevel 1 goto failed
  goto shortcut
)
"%FX%\csc.exe" /nologo /langversion:5 /codepage:65001 /target:winexe /platform:x64 /optimize+ /unsafe+ %BRAND_ICON% /resource:DetailExamples.png,BlinkView.DetailExamples.png /resource:gpu_preview.ptx,BlinkView.gpu_preview.ptx /resource:Assets\Cursors\Grab.cur,BlinkView.Grab.cur "/out:%OUT%\BlinkView.exe" /win32manifest:app.manifest /reference:"SharpDX.DXGI.dll" /reference:"SharpDX.Mathematics.dll" /reference:"SharpDX.Direct3D9.dll" /reference:"SharpDX.D3DCompiler.dll" /reference:"SharpDX.Direct3D11.dll" /reference:"SharpDX.dll" /reference:"%FX%\System.dll" /reference:"%FX%\System.Core.dll" /reference:"%FX%\System.IO.Compression.dll" /reference:"%FX%\System.Security.dll" /reference:"SharpCompress.dll" /reference:"Microsoft.Bcl.AsyncInterfaces.dll" /reference:"%WPF%\WindowsBase.dll" /reference:"%WPF%\PresentationCore.dll" /reference:"%WPF%\PresentationFramework.dll" /reference:"%FX%\System.Windows.Forms.dll" /reference:"%FX%\System.Xaml.dll" /reference:"%FX%\System.Web.Extensions.dll" /reference:"%FX%\System.Drawing.dll" AssemblyInfo.cs AppLog.cs PhotoColor.cs PhotoJpegScale.cs TallImagePolicy.cs LongRaster.cs ProcessMemory.cs BlinkView.cs PhotoHistory.cs FileNameSearch.cs ViewerFileSearch.cs ViewerClipboardImage.cs ClipboardFile.cs ClipboardPictureData.cs ClipboardText.cs LockedViewport.cs ViewerViewLock.cs ViewerGridView.cs ImageBooks.cs ComicClarity.cs ComicTrimDetector.cs ComicClarityShader.cs BookRangeStream.cs MobiReader.cs MobiKf8.cs MobiBook.cs MobiCover.cs MobiSpine.cs TiffBook.cs ComicCollection.cs ComicSpool.cs ComicWindow.cs ZipVolumeReader.cs ArchiveSource.cs EpubCatalog.cs PdfSource.cs PdfTraditional.cs PdfAnnotator.cs ViewerPdfAnnotate.cs PdfSelectionLayout.cs PdfTextSearch.cs ViewerPdfSearch.cs ViewerPdfSelection.cs OptionalPlugins.cs PluginCatalog.cs PluginSources\PdfPalette.cs ViewerPdfTraditional.cs ViewerOptionalPlugins.cs ViewerPdfPalette.cs ArchivePasswords.cs ViewerArchivePasswords.cs ExportBatch.cs ViewerExportBatch.cs ViewerDisplay.cs GridModes.cs ViewerPreferences.cs ViewerInfo.cs SamplePages.cs ViewerSamples.cs MarkedList.cs RenamePolicy.cs ListFolders.cs ViewerMarks.cs ViewerRename.cs NisRecovery.cs ViewerNisRecovery.cs RandomPlayback.cs ViewerRandomPlayback.cs ReadingMetrics.cs PhotoTimings.cs ReadingSignals.cs AdaptiveReading.cs DisplayDemand.cs DisplayWindow.cs DisplayBudget.cs DisplayScheduler.cs DecodeConcurrency.cs ResourcePolicy.cs PathAvailability.cs FolderDelta.cs ViewerResources.cs Incoming.cs WindowPeer.cs I18n.cs WindowsIntegration.cs FileStamp.cs ViewerWork.cs ViewerIncoming.cs ViewerComicVolumes.cs ViewerExchange.cs ViewerImageCopy.cs ViewerInspector.cs ViewerPhotoInfo.cs AnimatedPlayback.cs ViewerAnimation.cs ExternalProgram.cs PickRound.cs ViewerMenus.cs ViewerHoverUi.cs ViewerCrop.cs ViewerDetailView.cs ViewerHelp.cs ViewerGridFocus.cs ViewerRotation.cs RotationFilter.cs JpegDirectionWriter.cs ImageDirectionWriter.cs HeicDirectionWriter.cs PngDirectionWriter.cs WebpDirectionWriter.cs WebpNativeDecoder.cs AvifNativeDecoder.cs BmpDirectionWriter.cs ListReader.cs ViewerImport.cs FolderPages.cs ViewerPages.cs ViewerReadingProgress.cs OverlayText.cs FolderChanges.cs ViewerFolderSync.cs RecentFolders.cs ViewerRecent.cs FileFilter.cs FormulaEngine.cs PageNavigation.cs ViewportPlan.cs ViewerWorkflow.cs GridPlan.cs GridChecks.cs MangaSpreadPlan.cs ViewerGrid.cs ViewerPhotoCompare.cs GridRenderer.cs GridGpu.cs SingleGpuBridge.cs SingleGpuView.cs StripPlan.cs ViewerStrip.cs ViewerSelection.cs ViewerPickSession.cs CaptureSet.cs ViewerRatings.cs ViewerHandoff.cs ViewerBursts.cs PhotoRatingXmp.cs NisPolicy.cs NisChecks.cs NisSelfTest.cs NisGpu.cs NisAdapterOrder.cs NisWorker.cs ImageSurfaceNis.cs ViewerNis.cs GpuJpeg.cs JpegBenchmark.cs FolderCatalog.cs CatalogChecks.cs PhotoCatalog.cs PhotoCatalogChecks.cs PhotoDates.cs ViewerLibrary.cs ViewerFilters.cs FilterHistory.cs ViewerPresentation.cs SlideClock.cs ViewerSlideshow.cs PresentationGate.cs HeicPlan.cs HeicPlanChecks.cs HeicContainer.cs HeicProbeCache.cs EngineSelector.cs EngineHistory.cs HeicAdmission.cs HeicFastDecoder.cs HeicWic.cs FastImageDecoder.cs RawPreviewDecoder.cs RawDevelopment.cs RawAccelerated.cs RawFlashRaw.cs RawFocus.cs RawGpuAhd.cs RawBayer.cs ViewerRaw.cs RawWorkWindow.cs HeicHardware.cs LoadDiagnostics.cs HeicBatchBenchmark.cs HeicBenchCli.cs ViewerHeicBench.cs VerifiedFile.cs FileJournal.cs ShellFiles.cs ViewerFiles.cs FileJournalChecks.cs
if errorlevel 1 goto failed
:shortcut
"%FX%\csc.exe" /nologo /langversion:5 /codepage:65001 /target:winexe /platform:x64 /optimize+ %BRAND_ICON% "/out:%OUT%\ExplorerShortcut.exe" /reference:"%FX%\System.dll" /reference:"%FX%\System.Core.dll" /reference:"%FX%\System.IO.Compression.dll" /reference:"%FX%\System.Security.dll" /reference:"SharpCompress.dll" /reference:"Microsoft.Bcl.AsyncInterfaces.dll" /reference:"%FX%\System.Windows.Forms.dll" /reference:"%FX%\System.Drawing.dll" /reference:"%FX%\Microsoft.CSharp.dll" /reference:"%FX%\System.Web.Extensions.dll" I18n.cs ExplorerShortcut.cs
if errorlevel 1 goto failed
if exist "..\tools\reuse_shortcut.ps1" (
  powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "..\tools\reuse_shortcut.ps1" -Binary "%OUT%\ExplorerShortcut.exe" -Compiler "%FX%\csc.exe"
  if errorlevel 1 goto failed
)
echo Build succeeded: BlinkView.exe and ExplorerShortcut.exe
popd
exit /b 0
:usage
echo Usage: Build.cmd [output-directory] or Build.cmd fresh-output-directory --pmv2
exit /b 1
:missing
echo .NET Framework 4.8 compiler or WPF assemblies were not found.
echo Use a Windows 11 PC with .NET Framework 4.8 enabled.
:failed
echo Build failed. Keep this message for troubleshooting.
popd
exit /b 1
