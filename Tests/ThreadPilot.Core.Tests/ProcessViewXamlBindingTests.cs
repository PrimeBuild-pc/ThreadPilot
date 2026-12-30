namespace ThreadPilot.Core.Tests
{
    using System.Xml.Linq;

    public sealed class ProcessViewXamlBindingTests
    {
        private static readonly string ProcessViewPath = Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "..",
            "..",
            "Views",
            "ProcessView.xaml");

        [Fact]
        public void CpuSetDiagnostic_IsAReadOnlyDisplayNextToTheMaskPicker()
        {
            var serialized = File.ReadAllText(ProcessViewPath);
            Assert.Contains("ReadCpuSetDiagnosticCommand", serialized, StringComparison.Ordinal);
            Assert.Contains("CpuSetDiagnosticText", serialized, StringComparison.Ordinal);
            Assert.Contains("CoreMaskPickerHint", serialized, StringComparison.Ordinal);
            Assert.Contains("SelectedItem=\"{Binding SelectedCoreMask, Mode=TwoWay}\"", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void ProcessCpuColumn_UsesUnavailableAwareFormatting()
        {
            var serialized = File.ReadAllText(ProcessViewPath);

            Assert.Contains("CpuUsageDisplayConverter", serialized, StringComparison.Ordinal);
            Assert.Contains("Binding=\"{Binding CpuUsage, Converter={StaticResource CpuUsageDisplayConverter}}\"", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("Binding=\"{Binding CpuUsage, StringFormat=", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void PerformanceCpuColumn_UsesUnavailableAwareFormatting()
        {
            var performanceViewPath = Path.Combine(GetRepositoryRoot(), "Views", "PerformanceView.xaml");
            var serialized = File.ReadAllText(performanceViewPath);

            Assert.Contains(
                "Binding=\"{Binding CpuUsage, Converter={StaticResource CpuUsageDisplayConverter}, ConverterParameter=NoPercent}\"",
                serialized,
                StringComparison.Ordinal);
        }

        [Fact]
        public void LastOperationMessageBinding_IsDisplayOnly()
        {
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);
            var lastOperationBindings = document
                .Descendants()
                .SelectMany(element => element.Attributes().Select(attribute => new
                {
                    Element = element.Name.LocalName,
                    Attribute = attribute.Name.LocalName,
                    Value = attribute.Value,
                }))
                .Where(attribute => attribute.Value.Contains("SelectedProcessSummary.LastOperationMessage", StringComparison.Ordinal))
                .ToList();

            var binding = Assert.Single(lastOperationBindings);
            Assert.Equal("Text", binding.Attribute);
            Assert.Contains("Mode=OneWay", binding.Value, StringComparison.Ordinal);
        }

        [Fact]
        public void SelectedProcessSummaryBindings_AreNotUsedByEditableControls()
        {
            var editableControls = new HashSet<string>(StringComparer.Ordinal)
            {
                "CheckBox",
                "ComboBox",
                "DatePicker",
                "PasswordBox",
                "Slider",
                "TextBox",
                "ToggleButton",
            };
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);

            var editableSummaryBindings = document
                .Descendants()
                .Where(element => editableControls.Contains(element.Name.LocalName))
                .SelectMany(element => element.Attributes().Select(attribute => new
                {
                    Element = element.Name.LocalName,
                    Attribute = attribute.Name.LocalName,
                    Value = attribute.Value,
                }))
                .Where(attribute => attribute.Value.Contains("SelectedProcessSummary.", StringComparison.Ordinal))
                .ToList();

            Assert.Empty(editableSummaryBindings);
        }

        [Fact]
        public void CpuAssignmentMode_IsStagedTwoWayAndHasAccessibleHelp()
        {
            var serialized = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace)
                .ToString(SaveOptions.DisableFormatting);

            Assert.Contains("SelectedValue=\"{Binding SelectedCpuAssignmentMode, Mode=TwoWay}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("CpuAssignmentMode.AffinityMask", serialized, StringComparison.Ordinal);
            Assert.Contains("CpuAssignmentMode.IdealProcessor", serialized, StringComparison.Ordinal);
            Assert.Contains("CpuAssignmentMode.CpuSets", serialized, StringComparison.Ordinal);
            Assert.Contains("CpuAssignmentMode.Automatic", serialized, StringComparison.Ordinal);
            Assert.Contains("AutomationProperties.HelpText=\"{DynamicResource ProcessView_CpuAssignmentModeTooltip}\"", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void ProcessGridRowStyle_HighlightsSelectedRowsWithNeutralTheme()
        {
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("IsSelected", serialized, StringComparison.Ordinal);
            Assert.Contains("SoftSelectionBackgroundBrush", serialized, StringComparison.Ordinal);
            Assert.Contains("SoftSelectionBorderBrush", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("Property=\"BorderBrush\" Value=\"{DynamicResource AccentBrush}\"", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void ProcessGridContextMenu_MenuItemsUseStableDetachedMenuStyle()
        {
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("<ContextMenu", serialized, StringComparison.Ordinal);
            Assert.Contains("Style=\"{StaticResource ProcessContextMenuStyle}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("TargetType=\"{x:Type MenuItem}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("FontWeight\" Value=\"Normal\"", serialized, StringComparison.Ordinal);
            Assert.Contains("FontSize\" Value=\"{DynamicResource BodyFontSize}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Style=\"{StaticResource ProcessContextMenuItemStyle}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("ControlTemplate TargetType=\"{x:Type MenuItem}\"", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("FontWeight\" Value=\"{Binding", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("FontWeight\" Value=\"{TemplateBinding", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void ProcessGridContextMenu_DoesNotApplyMenuItemStyleToSeparators()
        {
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("<Separator", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("ItemContainerStyle", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("<Separator Style=\"{StaticResource ProcessContextMenuItemStyle}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("<Separator Style=\"{StaticResource ProcessContextMenuSeparatorStyle}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("TargetType=\"{x:Type Separator}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("ControlTemplate TargetType=\"{x:Type Separator}\"", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void ProcessGridContextMenu_UsesThemeAwareTemplateWithoutIconCheckGutter()
        {
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("TargetType=\"{x:Type ContextMenu}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("TargetType=\"{x:Type MenuItem}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("ControlTemplate TargetType=\"{x:Type MenuItem}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("x:Name=\"SubmenuArrow\"", serialized, StringComparison.Ordinal);
            Assert.Contains("PART_Popup", serialized, StringComparison.Ordinal);
            Assert.Contains("QuietRowHoverBackgroundBrush", serialized, StringComparison.Ordinal);
            Assert.Contains("CardSurfaceBrush", serialized, StringComparison.Ordinal);
            Assert.Contains("BorderSubtleBrush", serialized, StringComparison.Ordinal);
            Assert.Contains("TextPrimaryBrush", serialized, StringComparison.Ordinal);
            Assert.Contains("TextDisabledBrush", serialized, StringComparison.Ordinal);
            // The menu templates live in the view's resources; the CPU buttons use a shared size on purpose.
            var resources = document.Root!.Elements().First(element => element.Name.LocalName == "UserControl.Resources");
            Assert.DoesNotContain("Grid.IsSharedSizeScope", resources.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("IconPresenter", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("GlyphPanel", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("Checkmark", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("CheckMark", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("IconHost", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("CheckGlyph", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("SystemColors.Menu", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void ProcessGridContextMenu_ThemeResourceKeysExistInLightAndDarkThemes()
        {
            var themePaths = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Themes", "FluentLight.xaml"),
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Themes", "FluentDark.xaml"),
            };

            foreach (var themePath in themePaths)
            {
                var theme = File.ReadAllText(themePath);

                Assert.Contains("x:Key=\"BodyFontSize\"", theme, StringComparison.Ordinal);
                Assert.Contains("x:Key=\"CardSurfaceBrush\"", theme, StringComparison.Ordinal);
                Assert.Contains("x:Key=\"BorderSubtleBrush\"", theme, StringComparison.Ordinal);
                Assert.Contains("x:Key=\"TextPrimaryBrush\"", theme, StringComparison.Ordinal);
                Assert.Contains("x:Key=\"TextSecondaryBrush\"", theme, StringComparison.Ordinal);
                Assert.Contains("x:Key=\"TextDisabledBrush\"", theme, StringComparison.Ordinal);
                Assert.Contains("x:Key=\"QuietRowHoverBackgroundBrush\"", theme, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void ProcessGridContextMenu_ContainsExpectedActionsAndSubmenus()
        {
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("Header=\"{DynamicResource ProcessView_ApplyAffinity}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_ClearCpuSets}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_Rules}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_SaveCurrentRule}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_ApplyAffinitySaveRule}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_SetCpuPriority}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_PriorityBelowNormal}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_PriorityNormal}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_PriorityAboveNormal}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_PriorityHigh}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_RealtimeBlocked}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_SetMemoryPriority}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_PriorityVeryLow}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_PriorityLow}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_PriorityMedium}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_OpenLocation}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_CopyProcessInfo}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Header=\"{DynamicResource ProcessView_RefreshInfo}\"", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void ProcessToolbar_ExposesLockProcessListToggle()
        {
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("ProcessView_LockList", serialized, StringComparison.Ordinal);
            Assert.Contains("IsChecked=\"{Binding IsProcessListLocked}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("ProcessView_LockListTooltip", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void PausedAutomation_ShowsNoticeWithoutBlockingManualControls()
        {
            // Pausing automation stops saved rules only; manual process control must stay usable.
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.DoesNotContain("MonitoringDisabledOverlay", serialized, StringComparison.Ordinal);
            var notice = Assert.Single(
                document.Descendants(),
                element => element.Attributes().Any(attribute => attribute.Value == "{DynamicResource ProcessView_AutomationPaused}"));
            var visibility = notice.Attribute("Visibility")?.Value ?? string.Empty;
            Assert.Contains("IsAutomationMonitoringEnabled", visibility, StringComparison.Ordinal);
            Assert.Contains("InverseBoolToVisibilityConverter", visibility, StringComparison.Ordinal);
        }

        [Fact]
        public void MasksView_SelectedCpuTilesUseSubtleMaskSelectionResources()
        {
            var masksViewPath = Path.Combine(
                GetRepositoryRoot(),
                "Views",
                "MasksView.xaml");
            var document = XDocument.Load(masksViewPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("MaskSelectedBackgroundBrush", serialized, StringComparison.Ordinal);
            Assert.Contains("MaskSelectedBorderBrush", serialized, StringComparison.Ordinal);
            Assert.Contains("BorderThickness\" Value=\"1\"", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("SoftSelectionBackgroundBrush", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void MasksView_SelectedMaskListItemUsesReadableFluentSelection()
        {
            var masksViewPath = Path.Combine(
                GetRepositoryRoot(),
                "Views",
                "MasksView.xaml");
            var document = XDocument.Load(masksViewPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("x:Key=\"MaskListItemStyle\"", serialized, StringComparison.Ordinal);
            Assert.Contains("TargetType=\"{x:Type ListBoxItem}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("ItemContainerStyle=\"{StaticResource MaskListItemStyle}\"", serialized, StringComparison.Ordinal);
            Assert.Contains("MaskSelectedListBackgroundBrush", serialized, StringComparison.Ordinal);
            Assert.Contains("MaskSelectedBorderBrush", serialized, StringComparison.Ordinal);
            Assert.Contains("BorderThickness\" Value=\"1\"", serialized, StringComparison.Ordinal);
            Assert.Contains("Foreground\" Value=\"{DynamicResource TextFillColorPrimaryBrush}\"", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("TextOnAccentFillColorPrimaryBrush", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("AccentFillColorDefaultBrush", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void MainWindow_ContainsStartupMinimizedSuggestionOverlay()
        {
            var mainWindowPath = Path.Combine(GetRepositoryRoot(), "MainWindow.xaml");
            var document = XDocument.Load(mainWindowPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            Assert.Contains("StartupMinimizedSuggestionOverlay", serialized, StringComparison.Ordinal);
            Assert.Contains("MainWindow_StartupMinimizedSuggestionTitle", serialized, StringComparison.Ordinal);
            Assert.Contains("MainWindow_OpenSettings", serialized, StringComparison.Ordinal);
            Assert.Contains("MainWindow_DontShowAgain", serialized, StringComparison.Ordinal);
        }

        [Fact]
        public void MainWindow_QueuesStartupUpdateCheckOnceWithoutBlockingStartup()
        {
            var mainWindowBehaviorPath = Path.Combine(GetRepositoryRoot(), "MainWindow.Behaviors.partial.cs");
            var source = File.ReadAllText(mainWindowBehaviorPath);
            var updateCheckSection = source[
                source.IndexOf("private void QueueStartupUpdateCheck()", StringComparison.Ordinal)..source.IndexOf("private void UpdateLoadingStatus", StringComparison.Ordinal)];

            Assert.Contains("QueueStartupUpdateCheck();", source, StringComparison.Ordinal);
            Assert.Contains("Interlocked.Exchange(ref this.startupUpdateCheckStarted, 1)", updateCheckSection, StringComparison.Ordinal);
            Assert.Contains("TaskSafety.FireAndForget(this.CheckForUpdatesAtStartupAsync()", updateCheckSection, StringComparison.Ordinal);
            Assert.Contains("GetRequiredService<IUpdateService>()", updateCheckSection, StringComparison.Ordinal);
            Assert.Contains("CheckForUpdatesAsync(new UpdateCheckRequest(UpdateCheckTrigger.Startup))", updateCheckSection, StringComparison.Ordinal);
            Assert.Contains("MessageBox.Show", updateCheckSection, StringComparison.Ordinal);
            Assert.Contains("MessageBoxButton.YesNo", updateCheckSection, StringComparison.Ordinal);
            Assert.Contains("DownloadAndInstallAsync(result.Release)", updateCheckSection, StringComparison.Ordinal);
            Assert.Contains("Startup update check ignored failure", updateCheckSection, StringComparison.Ordinal);
        }

        [Fact]
        public void WideLayout_TableSizesToItsColumnsAndLeavesTheRestToTheDetails()
        {
            // A star column in the process table swallowed all free width and left a wide empty strip
            // next to a fixed 400 px details panel. The table must size to its columns; the code-behind
            // switches Priority to star only in the narrow layout, where the details sit below the table.
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);
            var columns = document.Descendants()
                .Single(element => element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == "ProcessList")
                .Descendants()
                .Where(element => element.Name.LocalName.StartsWith("DataGrid", StringComparison.Ordinal)
                    && element.Name.LocalName.EndsWith("Column", StringComparison.Ordinal))
                .ToList();

            Assert.NotEmpty(columns);
            Assert.All(columns, column => Assert.DoesNotContain("*", column.Attribute("Width")?.Value ?? string.Empty, StringComparison.Ordinal));

            // A pixel width from the visible columns, never Auto: an Auto column re-measured the DataGrid at
            // infinite width on every list refresh and doubled the CPU with the window open.
            var codeBehind = File.ReadAllText(ProcessViewPath + ".cs");
            Assert.DoesNotContain("GridLength.Auto", codeBehind, StringComparison.Ordinal);
            Assert.Contains("Math.Min(columns + chrome, this.workspaceSize.Width - DetailMinWidth)", codeBehind, StringComparison.Ordinal);
            Assert.Contains("private const double DetailMinWidth = 400;", codeBehind, StringComparison.Ordinal);
        }

        [Fact]
        public void LegacyActionSidePanel_IsGoneAndItsControlsLiveInTheVisiblePicker()
        {
            // The legacy side panel was Visibility="Collapsed" from v1.2.0 onwards, so the CPU
            // assignment mode picker and Apply button that v1.6.0 added to it were never on screen.
            // They now live in the Advanced Affinity Picker; nothing may be parked in a hidden pane.
            var document = XDocument.Load(ProcessViewPath, LoadOptions.PreserveWhitespace);
            var serialized = document.ToString(SaveOptions.DisableFormatting);

            // The core picker holds the primary apply action, so it is a plain card, never collapsed.
            var picker = Assert.Single(
                document.Descendants(),
                element => element.Attributes().Any(attribute =>
                    attribute.Name.LocalName == "Name" && attribute.Value == "CpuCoresCard"));
            var pickerXml = picker.ToString(SaveOptions.DisableFormatting);

            Assert.DoesNotContain(picker.AncestorsAndSelf(), element => element.Name.LocalName == "Expander");
            Assert.Contains("SelectedCpuAssignmentMode", pickerXml, StringComparison.Ordinal);
            Assert.Contains("ApplyPendingChangesCommand", document.ToString(), StringComparison.Ordinal);
            Assert.Contains("ProcessView_CpuCoresReadOnlyHint", pickerXml, StringComparison.Ordinal);

            // No control a user clicks may be parked in a statically collapsed container again.
            // ControlTemplate parts are exempt: a template child collapsed by default and revealed
            // by a trigger is normal WPF, and its Visibility says nothing about what is on screen.
            var hiddenCommands = document
                .Descendants()
                .Where(element => element.Attribute("Command") != null)
                .Where(element => !element.Ancestors().Any(ancestor => ancestor.Name.LocalName == "ControlTemplate"))
                .Where(element => element.AncestorsAndSelf().Any(ancestor =>
                    ancestor.Attribute("Visibility")?.Value == "Collapsed"))
                .Select(element => element.Attribute("Command")!.Value)
                .ToList();

            Assert.Empty(hiddenCommands);
        }

        private static string GetRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "ThreadPilot.csproj")))
            {
                directory = directory.Parent;
            }

            if (directory == null)
            {
                throw new InvalidOperationException("Repository root was not found.");
            }

            return directory.FullName;
        }
    }
}
