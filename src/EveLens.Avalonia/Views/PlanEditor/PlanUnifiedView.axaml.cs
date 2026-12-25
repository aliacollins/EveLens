// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EveLens.Avalonia.Converters;
using EveLens.Common.Data;
using EveLens.Common.Service;
using EveLens.Common.Enumerations;
using EveLens.Common.Enumerations.UISettings;
using EveLens.Common.Helpers;
using EveLens.Common.Models;
using EveLens.Common.Services;
using EveLens.Common.SettingsObjects;
using EveLens.Common.ViewModels;
using EveLens.Avalonia.ViewModels;
using EveLens.SkillPlanner;

using EveLens.SkillPlanner;
using EveLens.Avalonia.Services;
namespace EveLens.Avalonia.Views.PlanEditor
{
    public partial class PlanUnifiedView : UserControl
    {
        private PlanEditorViewModel? _viewModel;
        private PlanOptimizerViewModel? _optimizerVm;
        private PlanQueueManager? _queueVm;
        private string _currentFilter = "";
        private List<IPlanDisplayItem>? _currentDisplayItems;
        private List<PlanEntryDisplayItem>? _currentEntryItems;
        private HashSet<string> _previousEntryKeys = new();
        private HashSet<string> _recentlyMovedKeys = new();
        private string _activeSidebarTab = "Plan";
        private bool _isSidebarExpanded = true;
        private bool _showAdvanced;



        // Segment data for sidebar rendering
        private List<SegmentInfo> _segments = new();

        // Attribute color brushes
        private static readonly IBrush AttrIntBrush = new SolidColorBrush(Color.Parse("#FF4FC3F7"));
        private static readonly IBrush AttrPerBrush = new SolidColorBrush(Color.Parse("#FFEF5350"));
        private static readonly IBrush AttrChaBrush = new SolidColorBrush(Color.Parse("#FF66BB6A"));
        private static readonly IBrush AttrWilBrush = new SolidColorBrush(Color.Parse("#FFAB47BC"));
        private static readonly IBrush AttrMemBrush = new SolidColorBrush(Color.Parse("#FFFFA726"));
        private static readonly IBrush GoldBrush = new SolidColorBrush(Color.Parse("#FFE6A817"));

        private static IBrush GetAttributeBrush(EveAttribute attr) => attr switch
        {
            EveAttribute.Intelligence => AttrIntBrush,
            EveAttribute.Perception => AttrPerBrush,
            EveAttribute.Charisma => AttrChaBrush,
            EveAttribute.Willpower => AttrWilBrush,
            EveAttribute.Memory => AttrMemBrush,
            _ => Brushes.Gray
        };

        private static string GetAttributeShortName(EveAttribute attr) => attr switch
        {
            EveAttribute.Intelligence => "INT",
            EveAttribute.Perception => "PER",
            EveAttribute.Charisma => "CHA",
            EveAttribute.Willpower => "WIL",
            EveAttribute.Memory => "MEM",
            _ => attr.ToString()
        };

        private static string GetAttributeFullName(EveAttribute attr) => attr switch
        {
            EveAttribute.Intelligence => "Intelligence",
            EveAttribute.Perception => "Perception",
            EveAttribute.Charisma => "Charisma",
            EveAttribute.Willpower => "Willpower",
            EveAttribute.Memory => "Memory",
            _ => attr.ToString()
        };

        public PlanUnifiedView()
        {
            InitializeComponent();
            LocalizeControls();
        }

        private void LocalizeControls()
        {
            AddSkillsBtn.Content = Loc.Get("PlanEditor.AddSkills");
            CopyPlanBtn.Content = Loc.Get("PlanEditor.CopyPlan");
            GroupByAttrBtn.Content = Loc.Get("Plan.GroupByAttr");
            SidebarPlanTab.Content = Loc.Get("Sidebar.Plan");
            SidebarAddTab.Content = Loc.Get("Sidebar.Add");
            ToolTip.SetTip(CollapsedPlanBtn, Loc.Get("Sidebar.Plan"));
            ToolTip.SetTip(CollapsedAddBtn, Loc.Get("Sidebar.AddSkills"));
        }

        public void SetViewModel(PlanEditorViewModel viewModel)
        {
            _viewModel = viewModel;
            UpdateStatsHeader();
            Refresh();
            BuildSidebarContent();
        }

        public void RefreshSkillList(string filter)
        {
            _currentFilter = filter;
            Refresh();
        }

        #region Segmented List Building

        private void Refresh()
        {
            if (_viewModel?.DisplayPlan == null)
                return;

            // Update the new queue list control
            RefreshQueueList();

            Character? character = _viewModel.Character;
            PlanEntry[] entries = _viewModel.DisplayPlan.ToArray();

            // Build segmented display list
            var displayItems = new List<IPlanDisplayItem>();
            var entryItems = new List<PlanEntryDisplayItem>();
            _segments = new List<SegmentInfo>();

            // Identify segments by remap points
            var segmentEntries = new List<List<PlanEntry>>();
            var segmentRemapEntries = new List<PlanEntry?>(); // entry that has the remap point
            var currentSegment = new List<PlanEntry>();
            segmentEntries.Add(currentSegment);
            segmentRemapEntries.Add(null);

            foreach (var entry in entries)
            {
                if (entry.Remapping != null && currentSegment.Count > 0)
                {
                    // Start new segment
                    currentSegment = new List<PlanEntry>();
                    segmentEntries.Add(currentSegment);
                    segmentRemapEntries.Add(entry);
                }
                currentSegment.Add(entry);
            }

            // If first entry has a remap but we didn't split (it was the first),
            // record it on the first segment
            if (entries.Length > 0 && entries[0].Remapping != null)
                segmentRemapEntries[0] = entries[0];

            // Build display items for each segment
            for (int segIdx = 0; segIdx < segmentEntries.Count; segIdx++)
            {
                var segEntries = segmentEntries[segIdx];
                if (segEntries.Count == 0) continue;

                // Determine segment focus (dominant primary attribute pair)
                var attrCounts = new Dictionary<EveAttribute, int>();
                double totalSpPerHour = 0;
                var segTrainingTime = TimeSpan.Zero;

                foreach (var entry in segEntries)
                {
                    var pri = entry.Skill.PrimaryAttribute;
                    attrCounts.TryGetValue(pri, out int count);
                    attrCounts[pri] = count + 1;
                    totalSpPerHour += entry.SpPerHour;
                    segTrainingTime += entry.TrainingTime;
                }

                double avgSpPerHour = segEntries.Count > 0 ? totalSpPerHour / segEntries.Count : 0;

                // Find dominant primary and secondary
                var sortedAttrs = attrCounts.OrderByDescending(kv => kv.Value).ToList();
                var dominantPrimary = sortedAttrs.Count > 0 ? sortedAttrs[0].Key : EveAttribute.Intelligence;

                // Find dominant secondary among skills with the dominant primary
                var secCounts = new Dictionary<EveAttribute, int>();
                foreach (var entry in segEntries)
                {
                    if (entry.Skill.PrimaryAttribute == dominantPrimary)
                    {
                        var sec = entry.Skill.SecondaryAttribute;
                        secCounts.TryGetValue(sec, out int c);
                        secCounts[sec] = c + 1;
                    }
                }
                var dominantSecondary = secCounts.Count > 0
                    ? secCounts.OrderByDescending(kv => kv.Value).First().Key
                    : EveAttribute.Memory;

                string priShort = GetAttributeShortName(dominantPrimary);
                string secShort = GetAttributeShortName(dominantSecondary);
                string focusLabel = $"{GetAttributeFullName(dominantPrimary)} / {GetAttributeFullName(dominantSecondary)} Focus";

                // Store segment info for sidebar
                _segments.Add(new SegmentInfo
                {
                    Index = segIdx,
                    FocusLabel = focusLabel,
                    PrimaryShort = priShort,
                    SecondaryShort = secShort,
                    SkillCount = segEntries.Count,
                    TrainingTime = segTrainingTime,
                    AvgSpPerHour = avgSpPerHour,
                    DominantPrimary = dominantPrimary,
                    DominantSecondary = dominantSecondary,
                    RemapEntry = segmentRemapEntries[segIdx],
                });

                // Insert remap divider if this segment has a remap point
                if (segmentRemapEntries[segIdx] != null)
                {
                    var remapEntry = segmentRemapEntries[segIdx]!;
                    var rp = remapEntry.Remapping!;
                    bool isComputed = rp.Status == RemappingPointStatus.UpToDate;

                    if (isComputed)
                    {
                        // Build delta list comparing remap target to character's current attrs
                        var deltas = new List<AttributeDelta>();
                        var allAttrs = new[]
                        {
                            EveAttribute.Perception, EveAttribute.Memory,
                            EveAttribute.Willpower, EveAttribute.Intelligence, EveAttribute.Charisma
                        };
                        foreach (var attr in allAttrs)
                        {
                            int remapVal = (int)rp[attr];
                            int currentVal = character != null ? (int)character[attr].Base : remapVal;
                            int delta = remapVal - currentVal;
                            if (delta != 0)
                            {
                                deltas.Add(new AttributeDelta
                                {
                                    Name = GetAttributeShortName(attr),
                                    NewValue = remapVal,
                                    Delta = delta,
                                    ValueBrush = GetAttributeBrush(attr),
                                    DeltaBrush = delta > 0
                                        ? new SolidColorBrush(Color.Parse("#FF81C784"))
                                        : new SolidColorBrush(Color.Parse("#FFCF6679")),
                                });
                            }
                        }

                        // Remap availability
                        string availText = "";
                        IBrush? availBrush = null;
                        if (character is Character charModel)
                        {
                            DateTime remapNow = DateTime.UtcNow;
                            RemapAvailability remapState = charModel.RemapAvailability;
                            if (remapState.CanRemapAt(remapNow))
                            {
                                availText = Loc.Get("Plan.RemapAvailable");
                                availBrush = new SolidColorBrush(Color.Parse("#FF81C784"));
                            }
                            else
                            {
                                int daysUntil = remapState.DaysUntilTimedRemap(remapNow);
                                availText = string.Format(Loc.Get("Plan.RemapInDays"), daysUntil);
                                availBrush = new SolidColorBrush(Color.Parse("#FFFFD54F"));
                            }
                        }

                        displayItems.Add(new PlanRemapDivider
                        {
                            Intelligence = (int)rp[EveAttribute.Intelligence],
                            Perception = (int)rp[EveAttribute.Perception],
                            Willpower = (int)rp[EveAttribute.Willpower],
                            Charisma = (int)rp[EveAttribute.Charisma],
                            Memory = (int)rp[EveAttribute.Memory],
                            AttributeSummary = FormatRemapAttributes(rp),
                            IsComputed = true,
                            Deltas = deltas,
                            AvailabilityText = availText,
                            AvailabilityBrush = availBrush,
                            DominantPrimary = dominantPrimary,
                            DominantSecondary = dominantSecondary,
                            SourceEntry = remapEntry,
                        });
                    }
                    else
                    {
                        displayItems.Add(new PlanRemapDivider
                        {
                            AttributeSummary = "Not optimized",
                            IsComputed = false,
                            DominantPrimary = dominantPrimary,
                            DominantSecondary = dominantSecondary,
                            SourceEntry = remapEntry,
                        });
                    }
                }

                // Insert section header
                displayItems.Add(new PlanSectionHeader
                {
                    SegmentIndex = segIdx,
                    FocusLabel = focusLabel,
                    PrimaryShortName = priShort,
                    SecondaryShortName = secShort,
                    SkillCount = segEntries.Count,
                    TrainingTimeText = FormatTime(segTrainingTime),
                    AvgSpPerHourText = $"{avgSpPerHour:N0} SP/hr",
                    BackgroundBrush = PlanSectionHeader.GetFocusBackground(priShort),
                    AccentBrush = PlanSectionHeader.GetAccentBrush(priShort),
                });

                // Insert skill entries (with attribute group headers when sorted by attribute)
                bool groupByAttribute = _viewModel.SortCriteria == PlanEntrySort.PrimaryAttribute
                    || _viewModel.SortCriteria == PlanEntrySort.SecondaryAttribute;
                EveAttribute lastGroupAttr = EveAttribute.None;

                foreach (var entry in segEntries)
                {
                    if (groupByAttribute)
                    {
                        var groupAttr = _viewModel.SortCriteria == PlanEntrySort.PrimaryAttribute
                            ? entry.Skill.PrimaryAttribute
                            : entry.Skill.SecondaryAttribute;

                        if (groupAttr != lastGroupAttr)
                        {
                            lastGroupAttr = groupAttr;
                            string attrName = GetAttributeFullName(groupAttr);
                            int attrCount = segEntries.Count(e =>
                                (_viewModel.SortCriteria == PlanEntrySort.PrimaryAttribute
                                    ? e.Skill.PrimaryAttribute : e.Skill.SecondaryAttribute) == groupAttr);
                            var attrTime = segEntries
                                .Where(e => (_viewModel.SortCriteria == PlanEntrySort.PrimaryAttribute
                                    ? e.Skill.PrimaryAttribute : e.Skill.SecondaryAttribute) == groupAttr)
                                .Aggregate(TimeSpan.Zero, (sum, e) => sum + e.TrainingTime);

                            string priShortAttr = GetAttributeShortName(groupAttr);
                            displayItems.Add(new PlanSectionHeader
                            {
                                SegmentIndex = segIdx,
                                FocusLabel = $"{attrName} ({attrCount} skills)",
                                PrimaryShortName = priShortAttr,
                                SecondaryShortName = "",
                                SkillCount = attrCount,
                                TrainingTimeText = FormatTime(attrTime),
                                AvgSpPerHourText = "",
                                BackgroundBrush = PlanSectionHeader.GetFocusBackground(priShortAttr),
                                AccentBrush = PlanSectionHeader.GetAccentBrush(priShortAttr),
                            });
                        }
                    }

                    PlanEntryStatus status = DetermineStatus(entry, character);
                    var item = new PlanEntryDisplayItem(entry, status)
                    {
                        SegmentAverageSpPerHour = avgSpPerHour,
                    };

                    // Set trained level
                    if (entry.CharacterSkill != null)
                        item.TrainedLevel = (int)entry.CharacterSkill.Level;

                    entryItems.Add(item);
                    displayItems.Add(item);
                }
            }

            // Apply text filter — only filter skill entries, keep headers/dividers
            if (!string.IsNullOrEmpty(_currentFilter))
            {
                string lowerFilter = _currentFilter.ToLowerInvariant();
                var filteredDisplay = new List<IPlanDisplayItem>();
                var filteredEntries = new List<PlanEntryDisplayItem>();

                foreach (var item in displayItems)
                {
                    if (item is PlanEntryDisplayItem entryItem)
                    {
                        if (entryItem.SkillName.ToLowerInvariant().Contains(lowerFilter) ||
                            entryItem.GroupName.ToLowerInvariant().Contains(lowerFilter))
                        {
                            filteredDisplay.Add(entryItem);
                            filteredEntries.Add(entryItem);
                        }
                    }
                    else
                    {
                        // Keep section headers and dividers if there are matching entries after them
                        filteredDisplay.Add(item);
                    }
                }

                // Remove orphaned headers/dividers (those not followed by any skill entries)
                var cleanedDisplay = new List<IPlanDisplayItem>();
                for (int i = 0; i < filteredDisplay.Count; i++)
                {
                    if (filteredDisplay[i] is PlanEntryDisplayItem)
                    {
                        cleanedDisplay.Add(filteredDisplay[i]);
                    }
                    else
                    {
                        // Check if any skill entry follows before the next header/divider
                        bool hasFollowingEntry = false;
                        for (int j = i + 1; j < filteredDisplay.Count; j++)
                        {
                            if (filteredDisplay[j] is PlanEntryDisplayItem)
                            {
                                hasFollowingEntry = true;
                                break;
                            }
                            if (filteredDisplay[j] is PlanSectionHeader || filteredDisplay[j] is PlanRemapDivider)
                                break;
                        }
                        if (hasFollowingEntry)
                            cleanedDisplay.Add(filteredDisplay[i]);
                    }
                }

                displayItems = cleanedDisplay;
                entryItems = filteredEntries;
            }

            _currentDisplayItems = displayItems;
            _currentEntryItems = entryItems;

            // Set position flags and prerequisite-aware move availability on entry items
            for (int i = 0; i < entryItems.Count; i++)
            {
                var item = entryItems[i];
                item.IsFirstItem = (i == 0);
                item.IsLastItem = (i == entryItems.Count - 1);

                bool canUp = i > 0;
                if (canUp)
                {
                    var above = entryItems[i - 1];
                    if (item.Entry.IsDependentOf(above.Entry))
                        canUp = false;
                }
                item.CanMoveUp = canUp;

                bool canDown = i < entryItems.Count - 1;
                if (canDown)
                {
                    var below = entryItems[i + 1];
                    if (below.Entry.IsDependentOf(item.Entry))
                        canDown = false;
                }
                item.CanMoveDown = canDown;
            }

            // Apply move highlight
            if (_recentlyMovedKeys.Count > 0)
            {
                foreach (var item in entryItems)
                {
                    string key = $"{item.Entry.Skill.ID}_{item.Entry.Level}";
                    if (_recentlyMovedKeys.Contains(key))
                        item.IsRecentlyMoved = true;
                }
                _recentlyMovedKeys = new();
            }

            // Highlight newly-added skills
            var newKeys = new HashSet<string>(entryItems.Select(d => $"{d.Entry.Skill.ID}_{d.Entry.Level}"));
            if (_previousEntryKeys.Count > 0)
            {
                foreach (var item in entryItems)
                {
                    string key = $"{item.Entry.Skill.ID}_{item.Entry.Level}";
                    if (!_previousEntryKeys.Contains(key))
                        item.IsNewlyAdded = true;
                }
            }
            _previousEntryKeys = newKeys;

            RebuildItemsControlFromDisplayItems(displayItems);
            BuildTimelineBar();
            UpdateStatsHeader();
        }

        private void RebuildItemsControlFromDisplayItems(List<IPlanDisplayItem> items)
        {
            // Legacy — kept for compatibility but new queue list is primary
            RefreshQueueList();
        }

        private bool _queueEventsWired;

        private void RefreshQueueList()
        {
            if (_viewModel?.Plan == null) return;

            _queueVm ??= new PlanQueueManager();
            // Pass sorted display entries so the queue reflects attribute grouping
            var sortedEntries = _viewModel.DisplayPlan?.ToArray();
            _queueVm.Initialize(_viewModel.Plan, _viewModel.Character as Character, sortedEntries);

            // Priority bands follow the VM (which follows the plan's saved sorting
            // preferences), so a plan saved grouped reopens grouped.
            bool priorityBands = _viewModel.GroupByPriority;
            if (QueueListControl.GroupByPriority != priorityBands)
                QueueListControl.GroupByPriority = priorityBands;
            GroupByPriorityBtn.Content = priorityBands
                ? Loc.Get("Plan.GroupedByPriority") : Loc.Get("Plan.GroupByPriority");

            QueueListControl.SetViewModel(_queueVm);

            if (!_queueEventsWired)
            {
                QueueListControl.Reordered += OnQueueReordered;
                QueueListControl.SkillDoubleClicked += OnQueueSkillDoubleClicked;
                // Single-click selection feeds the sidebar's Selected Skill card —
                // the schedule design is a master-detail, not a double-click secret.
                QueueListControl.SelectionChanged += item =>
                {
                    _selectedQueueItem = item;
                    if (_activeSidebarTab == "Plan")
                        BuildSidebarContent();
                };
                // Level pips are editable: pip N retargets the skill to level N —
                // planning prerequisites in on the way up, cascading dependents out
                // on the way down.
                QueueListControl.LevelChangeRequested += (item, level) =>
                {
                    try
                    {
                        if (_viewModel?.Plan == null) return;
                        if (level > item.Level)
                            _viewModel.Plan.PlanTo(item.Skill, level);
                        else if (level < item.Level)
                            RemoveSkillLevelsAbove(item.Skill, level);
                        else
                            return;
                        _viewModel.UpdateDisplayPlan();
                        Refresh();
                        UpdateStatsHeader();
                        BuildSidebarContent();
                    }
                    catch (Exception ex)
                    {
                        AppServices.TraceService?.Trace(
                            $"PlanEditor: level change failed: {ex.Message}");
                    }
                };
                // Right-click menu on queue rows: reuse the full skill context menu (Plan to
                // level, move, priority, Insert Remap Point). The menu was previously only
                // attached in the legacy row builder that no longer renders, leaving the
                // advertised remap flow unreachable (Issue #71).
                QueueListControl.ContextMenuFactory = queueItem =>
                {
                    var displayItem = FindDisplayItemForQueueItem(queueItem);
                    return displayItem != null
                        ? BuildSkillContextMenu(displayItem)
                        : new ContextMenu();
                };
                _queueEventsWired = true;
            }
        }

        private void OnQueueReordered()
        {
            // The plan has been modified by drag-drop. Clear sort so the manual order persists.
            if (_viewModel != null)
            {
                _viewModel.ToggleSortColumn(PlanEntrySort.None);
                _viewModel.Plan.UpdateStatistics();
                _viewModel.UpdateDisplayPlan();
            }

            // Reset group button state
            QueueListControl.GroupByAttribute = false;
            GroupByAttrBtn.Content = Loc.Get("Plan.GroupByAttr");
            QueueListControl.GroupByPriority = false;
            GroupByPriorityBtn.Content = Loc.Get("Plan.GroupByPriority");

            UpdateStatsHeader();
            if (_activeSidebarTab == "Plan")
                BuildSidebarContent();
            UpdateParentStatusBar();
        }

        private void OnQueueSkillDoubleClicked(PlanQueueItem item)
        {
            ShowSkillDetail(item.Skill);
        }

        private static string FormatRemapAttributes(RemappingPoint rp)
        {
            return $"PER {rp[EveAttribute.Perception]}  MEM {rp[EveAttribute.Memory]}  " +
                   $"WIL {rp[EveAttribute.Willpower]}  INT {rp[EveAttribute.Intelligence]}  " +
                   $"CHA {rp[EveAttribute.Charisma]}";
        }

        #endregion

        #region Row Builders

        private Control BuildRemapDividerRow(PlanRemapDivider divider)
        {
            var border = new Border
            {
                Background = divider.BackgroundBrush,
                Padding = new Thickness(8, 4),
                BorderBrush = new SolidColorBrush(Color.Parse("#40E6A817")),
                BorderThickness = new Thickness(0, 1),
            };

            // Context menu for all remap dividers (computed or not)
            border.ContextMenu = BuildRemapContextMenu(divider);

            if (!divider.IsComputed)
            {
                // Uncomputed: compact one-liner with hint
                border.Child = new TextBlock
                {
                    Text = "\u25C7 " + Loc.Get("PlanEditor.RemapPointHint"),
                    FontSize = FontScaleService.Caption,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#99E6A817")),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                return border;
            }

            // Computed: compact one-liner — ◆ Remap — INT→24  PER→21  ... · saves Xd  ✓
            var line = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
            };

            line.Children.Add(new TextBlock
            {
                Text = "\u25C6 " + Loc.Get("PlanEditor.RemapPrefix"),
                FontSize = FontScaleService.Caption,
                FontWeight = FontWeight.Bold,
                Foreground = GoldBrush,
                VerticalAlignment = VerticalAlignment.Center,
            });

            // Show changed attributes with target values
            if (divider.Deltas.Count > 0)
            {
                foreach (var delta in divider.Deltas)
                {
                    line.Children.Add(new TextBlock
                    {
                        Text = $"{delta.Name}\u2192{delta.NewValue}",
                        FontSize = FontScaleService.Caption,
                        Foreground = delta.ValueBrush,
                        FontWeight = FontWeight.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }
            }
            else
            {
                // No changes — show all attributes
                line.Children.Add(new TextBlock
                {
                    Text = $"PER\u2192{divider.Perception}  MEM\u2192{divider.Memory}  WIL\u2192{divider.Willpower}  INT\u2192{divider.Intelligence}  CHA\u2192{divider.Charisma}",
                    FontSize = FontScaleService.Caption,
                    Foreground = new SolidColorBrush(Color.Parse("#FFD0D0D0")),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            // Time savings
            if (!string.IsNullOrEmpty(divider.TimeSavingsText))
            {
                line.Children.Add(new TextBlock
                {
                    Text = "\u00B7",
                    FontSize = FontScaleService.Caption,
                    Foreground = new SolidColorBrush(Color.Parse("#FF606060")),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                line.Children.Add(new TextBlock
                {
                    Text = divider.TimeSavingsText,
                    FontSize = FontScaleService.Caption,
                    Foreground = new SolidColorBrush(Color.Parse("#FF81C784")),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            // Availability icon
            if (!string.IsNullOrEmpty(divider.AvailabilityText))
            {
                bool isAvailable = divider.AvailabilityText.Contains("available", StringComparison.OrdinalIgnoreCase);
                line.Children.Add(new TextBlock
                {
                    Text = isAvailable ? "\u2713" : "\u23F0",
                    FontSize = FontScaleService.Caption,
                    Foreground = divider.AvailabilityBrush ?? new SolidColorBrush(Color.Parse("#FF909090")),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            border.Child = line;

            // Tooltip with full attribute breakdown
            var tooltipText = $"Remap to: PER {divider.Perception}  MEM {divider.Memory}  " +
                              $"WIL {divider.Willpower}  INT {divider.Intelligence}  CHA {divider.Charisma}";
            if (!string.IsNullOrEmpty(divider.AvailabilityText))
                tooltipText += $"\n{divider.AvailabilityText}";
            if (divider.Deltas.Count > 0)
            {
                tooltipText += "\n\nChanges:";
                foreach (var delta in divider.Deltas)
                {
                    string sign = delta.Delta > 0 ? "+" : "";
                    tooltipText += $"\n  {delta.Name}: {delta.NewValue} ({sign}{delta.Delta})";
                }
            }
            ToolTip.SetTip(border, tooltipText);

            return border;
        }

        private void ApplyMatchRemap(PlanRemapDivider divider)
        {
            if (divider.SourceEntry?.Remapping == null || _viewModel?.Plan == null) return;

            var planEntry = _viewModel.Plan.GetEntry(divider.SourceEntry.Skill, divider.SourceEntry.Level);
            if (planEntry?.Remapping == null) return;

            // Standard EVE remap: primary → 27 (base 17 + 10), secondary → 21 (base 17 + 4), rest → 17
            int baseVal = 17;
            int priVal = 27;
            int secVal = 21;

            var vals = new Dictionary<EveAttribute, int>
            {
                [EveAttribute.Intelligence] = baseVal,
                [EveAttribute.Perception] = baseVal,
                [EveAttribute.Charisma] = baseVal,
                [EveAttribute.Willpower] = baseVal,
                [EveAttribute.Memory] = baseVal,
            };
            vals[divider.DominantPrimary] = priVal;
            // Only set secondary if it's different from primary
            if (divider.DominantSecondary != divider.DominantPrimary)
                vals[divider.DominantSecondary] = secVal;

            planEntry.Remapping.SetAttributes(
                vals[EveAttribute.Intelligence],
                vals[EveAttribute.Perception],
                vals[EveAttribute.Charisma],
                vals[EveAttribute.Willpower],
                vals[EveAttribute.Memory]);

            _viewModel.UpdateDisplayPlan();
            Refresh();
            BuildSidebarContent();
        }

        private ContextMenu BuildRemapContextMenu(PlanRemapDivider divider)
        {
            var menu = new ContextMenu();

            string priName = GetAttributeShortName(divider.DominantPrimary);
            string secName = GetAttributeShortName(divider.DominantSecondary);

            // Auto-optimize
            var autoItem = new MenuItem { Header = "Auto-optimize all remap points" };
            autoItem.Click += (_, _) => EnsureOptimizationRun();
            menu.Items.Add(autoItem);

            // Match dominant attributes
            var matchItem = new MenuItem { Header = $"Match {priName}/{secName} ({priName} 27, {secName} 21)" };
            matchItem.Click += (_, _) => ApplyMatchRemap(divider);
            menu.Items.Add(matchItem);

            // Set manually (opens dialog)
            var manualItem = new MenuItem { Header = Loc.Get("PlanEditor.SetAttrsManually") };
            manualItem.Click += async (_, _) =>
            {
                try
                {
                    await OpenManualRemapDialog(divider);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error opening remap dialog: {ex}");
                }
            };
            menu.Items.Add(manualItem);

            menu.Items.Add(new Separator());

            // Remove remap point
            var removeItem = new MenuItem { Header = Loc.Get("PlanEditor.RemoveRemapPointLower") };
            removeItem.Click += (_, _) =>
            {
                if (_viewModel?.Plan == null || divider.SourceEntry == null) return;
                var planEntry = _viewModel.Plan.GetEntry(divider.SourceEntry.Skill, divider.SourceEntry.Level);
                if (planEntry != null)
                {
                    planEntry.Remapping = null!;
                    _viewModel.UpdateDisplayPlan();
                    Refresh();
                    BuildSidebarContent();
                }
            };
            menu.Items.Add(removeItem);

            return menu;
        }

        private async System.Threading.Tasks.Task OpenManualRemapDialog(PlanRemapDivider divider)
        {
            if (divider.SourceEntry?.Remapping == null || _viewModel?.Plan == null) return;

            var planEntry = _viewModel.Plan.GetEntry(divider.SourceEntry.Skill, divider.SourceEntry.Level);
            if (planEntry?.Remapping == null) return;

            var rp = planEntry.Remapping;
            var parentWindow = this.FindAncestorOfType<Window>();
            if (parentWindow == null) return;

            var dialog = new EveLens.Avalonia.Views.Dialogs.RemapAttributeDialog();
            dialog.Initialize(rp, divider.DominantPrimary, divider.DominantSecondary);
            await dialog.ShowDialog(parentWindow);

            if (dialog.WasApplied)
            {
                _viewModel.UpdateDisplayPlan();
                Refresh();
                BuildSidebarContent();
            }
        }

        private Control BuildSectionHeaderRow(PlanSectionHeader header)
        {
            var border = new Border
            {
                Background = header.BackgroundBrush,
                Padding = new Thickness(8, 5),
                Margin = new Thickness(0, header.SegmentIndex > 0 ? 2 : 0, 0, 0),
            };

            var grid = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto,Auto"),
            };

            // Colored accent strip
            var strip = new Border
            {
                Width = 3,
                Background = header.AccentBrush,
                CornerRadius = new CornerRadius(1),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            Grid.SetColumn(strip, 0);
            grid.Children.Add(strip);

            // Focus label
            var label = new TextBlock
            {
                Text = header.FocusLabel,
                FontSize = FontScaleService.Body,
                FontWeight = FontWeight.SemiBold,
                Foreground = header.AccentBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(label, 1);
            grid.Children.Add(label);

            // Skill count
            var countText = new TextBlock
            {
                Text = $"{header.SkillCount} {Loc.Get("PlanEditor.Skills")}",
                FontSize = FontScaleService.Small,
                Foreground = new SolidColorBrush(Color.Parse("#FF909090")),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            Grid.SetColumn(countText, 2);
            grid.Children.Add(countText);

            // Training time
            var timeText = new TextBlock
            {
                Text = header.TrainingTimeText,
                FontSize = FontScaleService.Small,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse("#FFF0F0F0")),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };
            Grid.SetColumn(timeText, 3);
            grid.Children.Add(timeText);

            border.Child = grid;
            return border;
        }

        private Control BuildSkillRow(PlanEntryDisplayItem item)
        {
            bool isOmega = item.Entry.OmegaRequired;

            var normalBg = item.RowBackground;
            var hoverBg = new SolidColorBrush(Color.Parse("#FF252540"));

            var border = new Border
            {
                Padding = new Thickness(0, 3),
                Background = normalBg,
                Cursor = new Cursor(StandardCursorType.Hand),
            };

            border.PointerEntered += (_, _) => border.Background = hoverBg;
            border.PointerExited += (_, _) => border.Background = normalBg;
            border.DoubleTapped += (_, _) => ShowSkillDetail(item.Entry.Skill);

            // Context menu on the skill row
            border.ContextMenu = BuildSkillContextMenu(item);

            var grid = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("*,100,45,75,75,65,60"),
            };

            // Column 0: Skill name with Omega badge, move buttons, indicators
            var namePanel = new Panel();

            // Newly added / recently moved indicators
            if (item.IsNewlyAdded)
            {
                namePanel.Children.Add(new Border
                {
                    Width = 3,
                    Background = new SolidColorBrush(Color.Parse("#FFE6A817")),
                    HorizontalAlignment = HorizontalAlignment.Left,
                });
            }
            else if (item.IsRecentlyMoved)
            {
                namePanel.Children.Add(new Border
                {
                    Width = 3,
                    Background = new SolidColorBrush(Color.Parse("#FFFFD54F")),
                    HorizontalAlignment = HorizontalAlignment.Left,
                });
            }

            var nameStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };

            // Skillbook not owned indicator
            bool needsBook = item.Entry.Level == 1
                && item.Entry.CharacterSkill != null
                && !item.Entry.CharacterSkill.IsOwned
                && !item.Entry.CharacterSkill.IsKnown;

            if (needsBook)
            {
                var bookBadge = new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#20CF6679")),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(3, 0),
                    Margin = new Thickness(0, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = Codicon.Icon(Codicon.Book, FontScaleService.Caption,
                        new SolidColorBrush(Color.Parse("#FFCF6679")))
                };
                ToolTip.SetTip(bookBadge, $"Skillbook not owned \u2014 {item.Entry.Skill.FormattedCost}");
                nameStack.Children.Add(bookBadge);
            }

            // Omega indicator — subtle if character is already Omega
            bool isCharOmega = _viewModel?.Character is Character c
                && c.EffectiveCharacterStatus == AccountStatus.Omega;

            if (isOmega)
            {
                if (isCharOmega)
                {
                    // Already Omega — subtle gray badge, no alarm color
                    var omegaBadge = new TextBlock
                    {
                        Text = "\u03A9",
                        FontSize = FontScaleService.Caption,
                        Foreground = new SolidColorBrush(Color.Parse("#FF707070")),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 4, 0),
                    };
                    ToolTip.SetTip(omegaBadge, "Omega skill \u2014 your account is Omega");
                    nameStack.Children.Add(omegaBadge);
                }
                else
                {
                    // Alpha account — highlight that Omega is needed
                    var omegaBadge = new Border
                    {
                        Background = new SolidColorBrush(Color.Parse("#20FFD54F")),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(3, 0),
                        Margin = new Thickness(0, 0, 4, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = "\u03A9",
                            FontSize = FontScaleService.Small,
                            FontWeight = FontWeight.Bold,
                            Foreground = new SolidColorBrush(Color.Parse("#FFFFD54F")),
                        }
                    };
                    ToolTip.SetTip(omegaBadge, "Requires Omega clone");
                    nameStack.Children.Add(omegaBadge);
                }
            }

            nameStack.Children.Add(new TextBlock
            {
                Text = item.SkillName,
                FontSize = FontScaleService.Body,
                FontWeight = FontWeight.SemiBold,
                Foreground = isOmega && !isCharOmega
                    ? new SolidColorBrush(Color.Parse("#FFFFD54F"))
                    : new SolidColorBrush(Color.Parse("#FFF0F0F0")),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            if (item.CanMoveUp)
            {
                var upBtn = new Button
                {
                    Content = Codicon.Icon(Codicon.ArrowUp, FontScaleService.Tiny),
                    Padding = new Thickness(3, 0),
                    CornerRadius = new CornerRadius(3),
                    Background = Brushes.Transparent,
                    Foreground = new SolidColorBrush(Color.Parse("#FF606060")),
                    BorderThickness = new Thickness(0),
                    Margin = new Thickness(6, 0, 0, 0),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    DataContext = item,
                };
                ToolTip.SetTip(upBtn, "Move Up");
                upBtn.Click += OnMoveItemUp;
                nameStack.Children.Add(upBtn);
            }

            if (item.CanMoveDown)
            {
                var downBtn = new Button
                {
                    Content = Codicon.Icon(Codicon.ArrowDown, FontScaleService.Tiny),
                    Padding = new Thickness(3, 0),
                    CornerRadius = new CornerRadius(3),
                    Background = Brushes.Transparent,
                    Foreground = new SolidColorBrush(Color.Parse("#FF606060")),
                    BorderThickness = new Thickness(0),
                    Margin = new Thickness(1, 0, 0, 0),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    DataContext = item,
                };
                ToolTip.SetTip(downBtn, "Move Down");
                downBtn.Click += OnMoveItemDown;
                nameStack.Children.Add(downBtn);
            }

            namePanel.Children.Add(nameStack);
            Grid.SetColumn(namePanel, 0);
            grid.Children.Add(namePanel);

            // Column 1: Training time
            var timeTb = new TextBlock
            {
                Text = item.TrainingTimeText,
                FontSize = FontScaleService.Small,
                Foreground = item.TimeBrush,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 8, 0),
            };
            ToolTip.SetTip(timeTb, item.FinishDateText);
            Grid.SetColumn(timeTb, 1);
            grid.Children.Add(timeTb);

            // Column 2: Rank
            grid.Children.Add(CreateCenteredText(item.RankText, 10,
                new SolidColorBrush(Color.Parse("#FF909090")), 2));

            // Column 3: Primary attribute pill
            grid.Children.Add(CreateAttributePill(item.PrimaryAttr, item.PrimaryAttrBrush,
                item.PrimaryAttrPillBg, 3));

            // Column 4: Secondary attribute pill
            grid.Children.Add(CreateAttributePill(item.SecondaryAttr, item.SecondaryAttrBrush,
                item.SecondaryAttrPillBg, 4));

            // Column 5: SP/hr (color-coded)
            var sphrTb = new TextBlock
            {
                Text = item.SpPerHourText,
                FontSize = FontScaleService.Small,
                Foreground = item.SpPerHourBrush,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 8, 0),
            };
            Grid.SetColumn(sphrTb, 5);
            grid.Children.Add(sphrTb);

            // Column 6: Level blocks (5 small rectangles)
            var levelPanel = BuildLevelBlocks(item.TrainedLevel, item.TargetLevel, item.IsCurrentlyTraining);
            Grid.SetColumn(levelPanel, 6);
            grid.Children.Add(levelPanel);

            border.Child = grid;
            return border;
        }

        private static Control CreateCenteredText(string text, double fontSize, IBrush foreground, int column)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                Foreground = foreground,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            Grid.SetColumn(tb, column);
            return tb;
        }

        private static Control CreateAttributePill(string text, IBrush foreground, IBrush background, int column)
        {
            var border = new Border
            {
                Background = background,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1),
                Margin = new Thickness(2, 2),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = text,
                    FontSize = FontScaleService.Caption,
                    Foreground = foreground,
                    HorizontalAlignment = HorizontalAlignment.Center,
                }
            };
            Grid.SetColumn(border, column);
            return border;
        }

        private Control BuildLevelBlocks(int trainedLevel, int targetLevel, bool isTraining)
        {
            // Theme-aware level blocks — accent color at various opacities
            var accentColor = Color.Parse("#FFE6A817");
            if (this.TryFindResource("EveAccentPrimary", this.ActualThemeVariant, out var accentRes) && accentRes is Color ac)
                accentColor = ac;

            var trainedBrush = new SolidColorBrush(accentColor);
            IBrush trainingBrush = Brushes.LimeGreen;
            if (this.TryFindResource("EveSuccessGreenBrush", this.ActualThemeVariant, out var greenRes) && greenRes is IBrush gb)
                trainingBrush = gb;
            var plannedBrush = new SolidColorBrush(new Color(80, accentColor.R, accentColor.G, accentColor.B));
            var emptyBrush = new SolidColorBrush(new Color(30, accentColor.R, accentColor.G, accentColor.B));

            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            for (int i = 1; i <= 5; i++)
            {
                IBrush fill;
                if (i <= trainedLevel)
                    fill = trainedBrush;
                else if (i == targetLevel && isTraining)
                    fill = trainingBrush;
                else if (i <= targetLevel)
                    fill = plannedBrush;
                else
                    fill = emptyBrush;

                panel.Children.Add(new Border
                {
                    Width = 10,
                    Height = 12,
                    CornerRadius = new CornerRadius(2),
                    Background = fill,
                });
            }

            return panel;
        }

        /// <summary>
        /// Maps a queue-row item back to its display item so the context menu operates on
        /// the same object graph as the rest of the editor (move state, remap flags, etc).
        /// Matches by skill ID + level — entries are unique per (skill, level) in a plan.
        /// </summary>
        private PlanEntryDisplayItem? FindDisplayItemForQueueItem(PlanQueueItem queueItem)
        {
            return _currentDisplayItems?
                .OfType<PlanEntryDisplayItem>()
                .FirstOrDefault(d => d.Entry.Skill.ID == queueItem.Entry.Skill.ID
                    && d.Entry.Level == queueItem.Entry.Level);
        }

        private ContextMenu BuildSkillContextMenu(PlanEntryDisplayItem item)
        {
            var menu = new ContextMenu();

            var planToMenu = new MenuItem { Header = Loc.Get("PlanEditor.PlanToLevel") };
            int currentLevel = (int)item.Entry.Level;
            for (int lvl = 1; lvl <= 5; lvl++)
            {
                int targetLevel = lvl;
                var mi = new MenuItem
                {
                    Header = $"Level {RomanNumeral(lvl)}",
                    IsEnabled = lvl != currentLevel,
                };
                mi.Click += (_, _) =>
                {
                    if (_viewModel?.Plan == null) return;
                    var plan = _viewModel.Plan;
                    int plannedLevel = plan.GetPlannedLevel(item.Entry.Skill);

                    if (targetLevel >= plannedLevel)
                    {
                        // Adding higher levels — PlanTo handles prerequisites
                        plan.PlanTo(item.Entry.Skill, targetLevel);
                    }
                    else
                    {
                        // Lowering — collect entries above target and cascade remove
                        var entriesToRemove = new List<PlanEntry>();
                        for (int i = plannedLevel; i > targetLevel; i--)
                        {
                            var entry = plan.GetEntry(item.Entry.Skill, i);
                            if (entry != null)
                                entriesToRemove.Add(entry);
                        }
                        if (entriesToRemove.Count > 0)
                        {
                            var op = plan.TryRemoveSet(entriesToRemove);
                            op.Perform();
                        }
                    }

                    _viewModel.UpdateDisplayPlan();
                    Refresh();
                    BuildSidebarContent();
                    UpdateParentStatusBar();
                };
                planToMenu.Items.Add(mi);
            }
            menu.Items.Add(planToMenu);

            // View Details — same as double-clicking the row (opens the sidebar detail pane).
            // Deliberately NO Move Up/Down/Top here: drag-and-drop owns reordering, and the
            // duplicated menu items operated on a stale index model (Issue #71 feedback).
            var details = new MenuItem { Header = Loc.Get("PlanEditor.ViewDetails") };
            details.Click += (_, _) => ShowSkillDetail(item.Entry.Skill);
            menu.Items.Add(details);

            // Priority is picked, not cycled: the old single item stepped 1 -> 2 -> ... -> 5
            // silently, so a click looked like nothing happened (Issue #135).
            var priority = new MenuItem { Header = Loc.Get("PlanEditor.ChangePriority") };
            for (int p = 1; p <= 5; p++)
            {
                int targetPriority = p;
                var mi = new MenuItem
                {
                    Header = string.Format(Loc.Get("PlanEditor.PriorityFmt"), p),
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = item.Entry.Priority == p,
                };
                mi.Click += (_, _) => OnChangePriorityItem(item, targetPriority);
                priority.Items.Add(mi);
            }
            menu.Items.Add(priority);

            menu.Items.Add(new Separator());

            bool hasRemap = item.Entry.Remapping != null;

            // Attribute remapping lives in its own window now — inline plan-table mutation
            // proved fragile and undiscoverable (Issue #71). One entry point, atomic apply.
            var optimizeItem = new MenuItem { Header = Loc.Get("PlanEditor.OptimizeAttributes") };
            optimizeItem.Click += (_, _) => OpenOptimizeWindow();
            menu.Items.Add(optimizeItem);

            if (hasRemap)
            {
                var removeRemap = new MenuItem { Header = Loc.Get("PlanEditor.RemoveRemapPoint") };
                removeRemap.Click += (_, _) =>
                {
                    if (_viewModel?.Plan == null) return;
                    var planEntry = _viewModel.Plan.GetEntry(item.Entry.Skill, item.Entry.Level);
                    if (planEntry == null) return;
                    planEntry.Remapping = null!;
                    _viewModel.UpdateDisplayPlan();
                    Refresh();
                    BuildSidebarContent();
                };
                menu.Items.Add(removeRemap);
            }

            menu.Items.Add(new Separator());

            var remove = new MenuItem { Header = Loc.Get("PlanEditor.RemoveFromPlan") };
            remove.Click += (_, _) => RemoveItem(item);
            menu.Items.Add(remove);

            return menu;
        }

        #endregion

        #region Timeline Bar

        private void BuildTimelineBar()
        {
            TimelineBar.Children.Clear();
            if (_segments.Count == 0) return;

            var totalTime = _segments.Sum(s => s.TrainingTime.TotalSeconds);
            if (totalTime <= 0) return;

            // Use the TimelineBar's actual width, fall back to parent
            double barWidth = TimelineBar.Bounds.Width;
            if (barWidth <= 0) barWidth = 800;

            foreach (var seg in _segments)
            {
                double fraction = seg.TrainingTime.TotalSeconds / totalTime;
                double width = Math.Max(2, fraction * barWidth);

                var segBorder = new Border
                {
                    Width = width,
                    Height = 6,
                    Background = PlanSectionHeader.GetAccentBrush(seg.PrimaryShort),
                };
                ToolTip.SetTip(segBorder, $"{seg.FocusLabel} - {FormatTime(seg.TrainingTime)}");
                TimelineBar.Children.Add(segBorder);
            }
        }

        #endregion

        #region Sidebar

        private void OnSidebarToggle(object? sender, RoutedEventArgs e)
        {
            _isSidebarExpanded = !_isSidebarExpanded;
            UpdateSidebarVisibility();
        }

        private void OnCollapsedSidebarClick(object? sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tab)
            {
                _activeSidebarTab = tab;
                SidebarPlanTab.IsChecked = tab == "Plan";
                SidebarAddTab.IsChecked = tab == "Add";

                _isSidebarExpanded = true;
                UpdateSidebarVisibility();
                BuildSidebarContent();
            }
        }

        private void UpdateSidebarVisibility()
        {
            SidebarExpanded.IsVisible = _isSidebarExpanded;
            SidebarCollapsed.IsVisible = !_isSidebarExpanded;
            SidebarBorder.Width = _isSidebarExpanded ? 280 : 36;
            SidebarToggle.IsChecked = _isSidebarExpanded;
        }

        private void OnSidebarTabClick(object? sender, RoutedEventArgs e)
        {
            _sidebarDetailSkill = null;

            if (sender == SidebarPlanTab)
                _activeSidebarTab = "Plan";
            else if (sender == SidebarAddTab)
                _activeSidebarTab = "Add";

            SidebarPlanTab.IsChecked = _activeSidebarTab == "Plan";
            SidebarAddTab.IsChecked = _activeSidebarTab == "Add";

            BuildSidebarContent();
        }

        private StaticSkill? _sidebarDetailSkill;
        private PlanQueueItem? _selectedQueueItem;

        private void BuildSidebarContent()
        {
            SidebarContent.Children.Clear();

            switch (_activeSidebarTab)
            {
                case "Plan":
                    BuildPlanPanel();
                    break;
                case "Add":
                    BuildAddPanel();
                    break;
                case "SkillDetail":
                    if (_sidebarDetailSkill != null)
                        BuildSkillDetailPanel(_sidebarDetailSkill);
                    else
                        BuildPlanPanel();
                    break;
            }
        }

        /// <summary>
        /// Removes all planned entries for the given skill above the target level.
        /// Uses TryRemoveSet for proper cascade removal of dependents.
        /// </summary>
        private void RemoveSkillLevelsAbove(StaticSkill skill, long targetLevel)
        {
            if (_viewModel?.Plan == null) return;
            var plan = _viewModel.Plan;
            int plannedLevel = plan.GetPlannedLevel(skill);

            var entriesToRemove = new List<PlanEntry>();
            for (int i = plannedLevel; i > targetLevel; i--)
            {
                var entry = plan.GetEntry(skill, i);
                if (entry != null)
                    entriesToRemove.Add(entry);
            }
            if (entriesToRemove.Count > 0)
            {
                var op = plan.TryRemoveSet(entriesToRemove);
                op.Perform();
            }
        }

        /// <summary>
        /// The sidebar's Selected Skill card: identity (name, rank, pair), where the
        /// entry sits in the plan (starts after, completes, training rate), what it
        /// unlocks, and a remove action — the inspector half of the schedule design.
        /// </summary>
        private void BuildSelectedSkillSection(PlanQueueItem item, Character? character)
        {
            var goldBrush = GoldBrush;
            var dimBrush = new SolidColorBrush(Color.Parse("#FF909090"));

            SidebarContent.Children.Add(new Border
            {
                Height = 1,
                Background = (IBrush)Application.Current!.FindResource("EveBorderBrush")!,
                Margin = new Thickness(0, 6, 0, 2),
            });
            SidebarContent.Children.Add(new TextBlock
            {
                Text = Loc.Get("PlanEditor.SelectedSkill").ToUpperInvariant(),
                FontSize = FontScaleService.Caption,
                Foreground = dimBrush,
            });
            SidebarContent.Children.Add(new TextBlock
            {
                Text = item.DisplayName,
                FontSize = FontScaleService.Subheading,
                FontWeight = FontWeight.Bold,
                Foreground = goldBrush,
                TextWrapping = TextWrapping.Wrap,
            });
            SidebarContent.Children.Add(new TextBlock
            {
                Text = $"{Loc.Get("Eve.Rank")} {item.Skill.Rank} · " +
                       $"{item.Skill.PrimaryAttribute} / {item.Skill.SecondaryAttribute}",
                FontSize = FontScaleService.Small,
                Foreground = new SolidColorBrush(Color.Parse("#FFB59CD9")),
            });
            SidebarContent.Children.Add(new TextBlock
            {
                Text = FormatTime(item.TrainingTime),
                FontSize = FontScaleService.Heading,
                FontWeight = FontWeight.SemiBold,
                Foreground = (IBrush)Application.Current!.FindResource("EveTextPrimaryBrush")!,
            });

            // In this plan: position, projected completion, live rate.
            SidebarContent.Children.Add(new TextBlock
            {
                Text = Loc.Get("PlanEditor.InThisPlan").ToUpperInvariant(),
                FontSize = FontScaleService.Caption,
                Foreground = dimBrush,
                Margin = new Thickness(0, 6, 0, 0),
            });
            var items = QueueListControl.QueueItems;
            int index = -1;
            for (int i = 0; i < items.Count; i++)
                if (items[i] == item) { index = i; break; }

            // The inspector and the list must feel like ONE surface: locate scrolls
            // the entry into view, the arrows reorder without touching the mouse-drag.
            var actionRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(0, 2, 0, 0),
            };
            var locateBtn = new Button
            {
                Content = Codicon.IconText(Codicon.Target,
                    Loc.Get("PlanEditor.LocateInPlan"), FontScaleService.Caption),
                FontSize = FontScaleService.Caption,
                Padding = new Thickness(8, 2),
                CornerRadius = new CornerRadius(10),
            };
            var capturedForLocate = item;
            locateBtn.Click += (_, _) => QueueListControl.ScrollToItem(capturedForLocate);
            actionRow.Children.Add(locateBtn);
            if (index > 0)
            {
                var upBtn = new Button
                {
                    Content = Codicon.Icon(Codicon.ArrowUp, FontScaleService.Caption),
                    Padding = new Thickness(8, 2), CornerRadius = new CornerRadius(10),
                    DataContext = item,
                };
                ToolTip.SetTip(upBtn, Loc.Get("PlanEditor.MoveUp"));
                upBtn.Click += OnMoveItemUp;
                actionRow.Children.Add(upBtn);
            }
            if (index >= 0 && index < items.Count - 1)
            {
                var downBtn = new Button
                {
                    Content = Codicon.Icon(Codicon.ArrowDown, FontScaleService.Caption),
                    Padding = new Thickness(8, 2), CornerRadius = new CornerRadius(10),
                    DataContext = item,
                };
                ToolTip.SetTip(downBtn, Loc.Get("PlanEditor.MoveDown"));
                downBtn.Click += OnMoveItemDown;
                actionRow.Children.Add(downBtn);
            }
            SidebarContent.Children.Add(actionRow);
            if (index > 0)
                SidebarContent.Children.Add(SidebarKeyValue(
                    Loc.Get("Optimizer.StartsAfter"), items[index - 1].DisplayName, goldBrush));
            if (index >= 0)
            {
                TimeSpan through = TimeSpan.Zero;
                for (int i = 0; i <= index; i++)
                    through += items[i].TrainingTime;
                SidebarContent.Children.Add(SidebarKeyValue(
                    Loc.Get("PlanEditor.Completes"),
                    PlanSchedule.CompletionDate(DateTime.UtcNow, through).ToString("MMM d, yyyy"), null));
            }
            if (character != null)
            {
                float rate = character.GetBaseSPPerHour(item.Skill);
                SidebarContent.Children.Add(SidebarKeyValue(
                    Loc.Get("PlanEditor.TrainingRate"), $"{rate:N0} SP/h", null));
            }
            // Show the total remaining to reach this target. Without a pilot,
            // use the same starting point as a pilot with zero SP in this skill.
            long requiredSp = character?.GetSPToTrain(item.Entry)
                ?? item.Skill.GetPointsRequiredForLevel(item.Level);
            SidebarContent.Children.Add(SidebarKeyValue(
                Loc.Get("PlanEditor.SPToTrain"), requiredSp.ToString("N0"), null));

            // Unlocks: the doors this level opens.
            var dependents = StaticSkills.GetDependentSkills(item.Skill);
            if (dependents.Count > 0)
            {
                SidebarContent.Children.Add(new TextBlock
                {
                    Text = Loc.Get("PlanEditor.Unlocks").ToUpperInvariant(),
                    FontSize = FontScaleService.Caption,
                    Foreground = dimBrush,
                    Margin = new Thickness(0, 6, 0, 0),
                });
                // Five pills, then a count: a wall of gold outlines competed with
                // the plan itself for attention. Muted borders, dim text.
                var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
                var mutedBorder = new SolidColorBrush(Color.Parse("#44E6A817"));
                foreach (var dep in dependents.OrderBy(d => d.Skill.LocalizedName).Take(5))
                {
                    wrap.Children.Add(new Border
                    {
                        BorderBrush = mutedBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(8, 2),
                        Margin = new Thickness(0, 0, 4, 4),
                        Child = new TextBlock
                        {
                            Text = dep.Skill.LocalizedName,
                            FontSize = FontScaleService.Caption,
                            Foreground = new SolidColorBrush(Color.Parse("#FFB8AE8E")),
                        },
                    });
                }
                if (dependents.Count > 5)
                {
                    wrap.Children.Add(new TextBlock
                    {
                        Text = string.Format(Loc.Get("PlanEditor.MoreFmt"), dependents.Count - 5),
                        FontSize = FontScaleService.Caption,
                        Foreground = new SolidColorBrush(Color.Parse("#FF909090")),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(2, 0, 0, 4),
                    });
                }
                SidebarContent.Children.Add(wrap);
            }

            // Remove from plan — cascades through dependents via TryRemoveSet.
            var removeBtn = new Button
            {
                Content = Codicon.IconText(Codicon.Trash, Loc.Get("PlanEditor.RemoveFromPlan"),
                    FontScaleService.Small,
                    (IBrush)Application.Current!.FindResource("EveErrorRedBrush")!),
                FontSize = FontScaleService.Small,
                Foreground = (IBrush)Application.Current!.FindResource("EveErrorRedBrush")!,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0, 4),
                Margin = new Thickness(0, 4, 0, 0),
            };
            removeBtn.Click += (_, _) =>
            {
                RemoveSkillLevelsAbove(item.Skill, item.Level - 1);
                _selectedQueueItem = null;
                _viewModel!.UpdateDisplayPlan();
                Refresh();
                UpdateStatsHeader();
                BuildSidebarContent();
            };
            SidebarContent.Children.Add(removeBtn);
        }

        private Control SidebarKeyValue(string label, string value, IBrush? valueBrush)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = FontScaleService.Small,
                Foreground = new SolidColorBrush(Color.Parse("#FF909090")),
            });
            var v = new TextBlock
            {
                Text = value,
                FontSize = FontScaleService.Small,
                FontWeight = FontWeight.SemiBold,
                Foreground = valueBrush ??
                    (IBrush)Application.Current!.FindResource("EveTextPrimaryBrush")!,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            Grid.SetColumn(v, 1);
            grid.Children.Add(v);
            return grid;
        }

        private void ShowSkillDetail(StaticSkill skill)
        {
            _sidebarDetailSkill = skill;
            _activeSidebarTab = "SkillDetail";
            SidebarPlanTab.IsChecked = false;
            SidebarAddTab.IsChecked = false;
            BuildSidebarContent();
        }

        private void BuildSkillDetailPanel(StaticSkill skill)
        {
            var character = _viewModel?.Character as Character;
            var accentBrush = (IBrush)Application.Current!.FindResource("EveAccentPrimaryBrush")!;
            var secondaryBrush = (IBrush)Application.Current!.FindResource("EveTextSecondaryBrush")!;
            var primaryBrush = (IBrush)Application.Current!.FindResource("EveTextPrimaryBrush")!;
            var disabledBrush = (IBrush)Application.Current!.FindResource("EveTextDisabledBrush")!;
            var warningBrush = (IBrush)Application.Current!.FindResource("EveWarningYellowBrush")!;
            var errorBrush = (IBrush)Application.Current!.FindResource("EveErrorRedBrush")!;

            var charSkill = character?.Skills[skill.ID];
            long currentLevel = charSkill?.Level ?? 0;
            int plannedLevel = _viewModel?.Plan?.GetPlannedLevel(skill) ?? 0;

            // ── Back button ──
            var backBtn = new Button
            {
                Content = "\u2190 " + Loc.Get("PlanEditor.Back"),
                Background = Brushes.Transparent,
                Foreground = secondaryBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0, 2),
                Cursor = new Cursor(StandardCursorType.Hand),
                FontSize = FontScaleService.Small,
            };
            backBtn.Click += (_, _) =>
            {
                _sidebarDetailSkill = null;
                _activeSidebarTab = "Plan";
                SidebarPlanTab.IsChecked = true;
                SidebarAddTab.IsChecked = false;
                BuildSidebarContent();
            };
            SidebarContent.Children.Add(backBtn);

            // ── Hero card ──
            var heroCard = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#10E6A817")),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10),
            };
            var heroStack = new StackPanel { Spacing = 4 };
            heroStack.Children.Add(new TextBlock
            {
                Text = skill.LocalizedName,
                FontSize = FontScaleService.Subheading,
                FontWeight = FontWeight.SemiBold,
                Foreground = accentBrush,
            });

            // Interactive level blocks — click to plan/downgrade
            var levelPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
            for (int i = 1; i <= 5; i++)
            {
                bool trained = i <= currentLevel;
                bool planned = !trained && _viewModel?.Plan?.IsPlanned(skill, i) == true;

                var block = new Border
                {
                    Width = 28, Height = 12,
                    CornerRadius = new CornerRadius(2),
                    Background = trained ? accentBrush
                        : planned ? new SolidColorBrush(Color.Parse("#FF4CAF50"))
                        : new SolidColorBrush(Color.Parse("#FF2A2A3A")),
                    Cursor = trained ? null : new Cursor(StandardCursorType.Hand),
                };

                if (!trained)
                {
                    int capturedLevel = i;
                    block.Tapped += async (_, _) =>
                    {
                        if (_viewModel?.Plan == null) return;

                        if (planned && capturedLevel < plannedLevel)
                        {
                            bool confirmed = await ShowDowngradeConfirmation(skill, capturedLevel);
                            if (!confirmed) return;
                            RemoveSkillLevelsAbove(skill, capturedLevel);
                        }
                        else if (!planned)
                        {
                            _viewModel.Plan.PlanTo(skill, capturedLevel);
                        }

                        _viewModel.UpdateDisplayPlan();
                        Refresh();
                        UpdateStatsHeader();
                        ShowSkillDetail(skill);
                    };

                    ToolTip.SetTip(block, planned ? $"Downgrade to {capturedLevel}" : $"Plan to {capturedLevel}");
                }
                else
                {
                    ToolTip.SetTip(block, $"Level {i} (trained)");
                }

                levelPanel.Children.Add(block);
            }
            heroStack.Children.Add(levelPanel);

            heroStack.Children.Add(new TextBlock
            {
                Text = $"Rank {skill.Rank}  \u00B7  {skill.PrimaryAttribute} / {skill.SecondaryAttribute}",
                FontSize = FontScaleService.Small,
                Foreground = disabledBrush,
            });
            heroCard.Child = heroStack;
            SidebarContent.Children.Add(heroCard);

            // ── Description ──
            if (!string.IsNullOrWhiteSpace(skill.Description))
            {
                SidebarContent.Children.Add(new TextBlock
                {
                    Text = skill.Description,
                    FontSize = FontScaleService.Small,
                    Foreground = secondaryBrush,
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            // ── Plan to / Remove actions ──
            if (character != null && _viewModel?.Plan != null)
            {
                var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };

                if (currentLevel < 5)
                {
                    btnRow.Children.Add(new TextBlock
                    {
                        Text = Loc.Get("PlanEditor.PlanTo"),
                        FontSize = FontScaleService.Small,
                        Foreground = secondaryBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    });

                    for (int lvl = 1; lvl <= 5; lvl++)
                    {
                        if (lvl <= currentLevel) continue;

                        int capturedLevel = lvl;
                        bool alreadyPlanned = _viewModel.Plan.IsPlanned(skill, lvl);
                        var planBtn = new Button
                        {
                            Content = lvl.ToString(),
                            MinWidth = 32, MinHeight = 26,
                            Padding = new Thickness(6, 2),
                            FontSize = FontScaleService.Small,
                            FontWeight = FontWeight.SemiBold,
                            IsEnabled = !alreadyPlanned,
                            Background = alreadyPlanned
                                ? new SolidColorBrush(Color.Parse("#FF2A2A3A"))
                                : new SolidColorBrush(Color.Parse("#30E6A817")),
                            Foreground = alreadyPlanned ? disabledBrush : accentBrush,
                            CornerRadius = new CornerRadius(4),
                        };
                        planBtn.Click += (_, _) =>
                        {
                            _viewModel.Plan.PlanTo(skill, capturedLevel);
                            _viewModel.UpdateDisplayPlan();
                            Refresh();
                            UpdateStatsHeader();
                            ShowSkillDetail(skill);
                        };
                        btnRow.Children.Add(planBtn);
                    }
                }

                // Remove from plan link
                if (plannedLevel > 0)
                {
                    var removeBtn = new Button
                    {
                        Content = Loc.Get("PlanEditor.Remove"),
                        Background = Brushes.Transparent,
                        Foreground = errorBrush,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(8, 2),
                        Cursor = new Cursor(StandardCursorType.Hand),
                        FontSize = FontScaleService.Small,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    removeBtn.Click += async (_, _) =>
                    {
                        bool confirmed = await ShowDowngradeConfirmation(skill, 0);
                        if (!confirmed) return;
                        RemoveSkillLevelsAbove(skill, currentLevel);
                        _viewModel!.UpdateDisplayPlan();
                        Refresh();
                        UpdateStatsHeader();
                        ShowSkillDetail(skill);
                    };
                    btnRow.Children.Add(removeBtn);
                }

                SidebarContent.Children.Add(btnRow);
            }

            // ── Unlocked Skills ──
            var dependents = StaticSkills.GetDependentSkills(skill);
            if (dependents.Count > 0)
            {
                SidebarContent.Children.Add(new TextBlock
                {
                    Text = $"Unlocks Skills ({dependents.Count})",
                    FontSize = FontScaleService.Small,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = primaryBrush,
                    Margin = new Thickness(0, 4, 0, 2),
                });

                var skillsWrap = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (var dep in dependents.OrderBy(d => d.Skill.LocalizedName))
                {
                    var capturedSkill = dep.Skill;
                    var chip = new Button
                    {
                        Content = dep.Skill.LocalizedName,
                        Background = new SolidColorBrush(Color.Parse("#18FFFFFF")),
                        Foreground = accentBrush,
                        BorderThickness = new Thickness(0),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(8, 3),
                        Margin = new Thickness(0, 0, 4, 4),
                        Cursor = new Cursor(StandardCursorType.Hand),
                        FontSize = FontScaleService.Small,
                    };
                    chip.Click += (_, _) => ShowSkillDetail(capturedSkill);
                    skillsWrap.Children.Add(chip);
                }
                SidebarContent.Children.Add(skillsWrap);
            }

            // ── Items requiring this skill (with icons) ──
            var items = StaticSkills.GetItemsRequiringSkill(skill);
            if (items.Count > 0)
            {
                var byLevel = items
                    .Select(item => new { Item = item, RequiredLevel = item.Prerequisites.Where(p => p.Skill.ID == skill.ID).Max(p => p.Level) })
                    .GroupBy(x => x.RequiredLevel)
                    .OrderBy(g => g.Key);

                foreach (var group in byLevel)
                {
                    var groupItems = group.OrderBy(x => x.Item.Name).ToList();
                    SidebarContent.Children.Add(new TextBlock
                    {
                        Text = $"Enables at Level {group.Key} ({groupItems.Count})",
                        FontSize = FontScaleService.Small,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = primaryBrush,
                        Margin = new Thickness(0, 4, 0, 2),
                    });

                    var itemsList = new StackPanel { Spacing = 2 };
                    int limit = 12;
                    foreach (var x in groupItems.Take(limit))
                    {
                        var row = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                        };

                        var icon = new Image
                        {
                            Width = 24, Height = 24,
                            Stretch = Stretch.Uniform,
                        };
                        LoadItemIconAsync(icon, x.Item.ID);
                        row.Children.Add(icon);

                        row.Children.Add(new TextBlock
                        {
                            Text = x.Item.LocalizedName,
                            FontSize = FontScaleService.Small,
                            Foreground = secondaryBrush,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        });

                        itemsList.Children.Add(row);
                    }
                    if (groupItems.Count > limit)
                    {
                        itemsList.Children.Add(new TextBlock
                        {
                            Text = $"+{groupItems.Count - limit} more",
                            FontSize = FontScaleService.Small,
                            Foreground = disabledBrush,
                            FontStyle = FontStyle.Italic,
                            Margin = new Thickness(30, 0, 0, 0),
                        });
                    }
                    SidebarContent.Children.Add(itemsList);
                }
            }
        }

        private async System.Threading.Tasks.Task<bool> ShowDowngradeConfirmation(StaticSkill skill, int targetLevel)
        {
            var parentWindow = this.FindAncestorOfType<Window>();
            if (parentWindow == null) return false;

            string message = targetLevel == 0
                ? $"Remove {skill.LocalizedName} from this plan?\n\nThis will also remove any skills in the plan that depend on it."
                : $"Downgrade {skill.LocalizedName} to level {targetLevel}?\n\nSkills in the plan that require a higher level will also be removed.";

            var result = false;
            var dialog = new Window
            {
                Title = Loc.Get("PlanEditor.ConfirmChange"),
                Width = 380, Height = 180,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = (IBrush)Application.Current!.FindResource("EveBackgroundDarkBrush")!,
                CanResize = false,
                Content = new StackPanel
                {
                    Margin = new Thickness(20),
                    Spacing = 16,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = message,
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = FontScaleService.Body,
                            Foreground = (IBrush)Application.Current!.FindResource("EveTextPrimaryBrush")!,
                        },
                    }
                }
            };

            var btnPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8,
            };

            var cancelBtn = new Button
            {
                Content = Loc.Get("Action.Cancel"),
                MinWidth = 80,
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            cancelBtn.Click += (_, _) => dialog.Close();

            var confirmBtn = new Button
            {
                Content = targetLevel == 0 ? Loc.Get("PlanEditor.Remove") : Loc.Get("PlanEditor.Downgrade"),
                MinWidth = 80,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Foreground = (IBrush)Application.Current!.FindResource("EveErrorRedBrush")!,
            };
            confirmBtn.Click += (_, _) => { result = true; dialog.Close(); };

            btnPanel.Children.Add(cancelBtn);
            btnPanel.Children.Add(confirmBtn);
            ((StackPanel)dialog.Content).Children.Add(btnPanel);

            await dialog.ShowDialog(parentWindow);
            return result;
        }

        private static async void LoadItemIconAsync(Image target, int typeId)
        {
            if (typeId <= 0) return;
            try
            {
                var url = ImageHelper.GetTypeImageURL(typeId, 32);
                var skBitmap = await ImageService.GetImageAsync(url).ConfigureAwait(false);
                if (skBitmap != null)
                {
                    var converted = DrawingImageToAvaloniaConverter.Instance.Convert(
                        skBitmap, typeof(Bitmap), null, System.Globalization.CultureInfo.InvariantCulture);
                    if (converted is Bitmap bitmap)
                    {
                        Dispatcher.UIThread.Post(() => target.Source = bitmap);
                    }
                }
            }
            catch { /* Non-critical — show blank icon */ }
        }

        #region Plan Tab

        private void BuildPlanPanel()
        {
            if (_viewModel == null) return;

            var character = _viewModel.Character as Character;
            var stats = _viewModel.PlanStats;

            // ── Hero card: Training time ──
            var heroCard = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#10E6A817")),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10),
                Margin = new Thickness(0, 0, 0, 6),
            };
            var heroStack = new StackPanel { Spacing = 2 };

            // One compact line, not a second hero: the stats band above the list
            // already carries the headline — duplicating it at full size wasted the
            // inspector's space (review point 3).
            heroStack.Children.Add(new TextBlock
            {
                Text = FormatTime(stats.TrainingTime),
                FontSize = FontScaleService.Subheading,
                FontWeight = FontWeight.Bold,
                Foreground = (IBrush)Application.Current!.FindResource("EveTextPrimaryBrush")!,
            });

            int totalEntries = _viewModel.EntryCount;
            int trainedCount = 0;
            if (_currentEntryItems != null)
                trainedCount = _currentEntryItems.Count(e => e.Status == PlanEntryStatus.Trained);
            int remaining = totalEntries - trainedCount;

            heroStack.Children.Add(new TextBlock
            {
                Text = trainedCount > 0
                    ? $"{remaining} {Loc.Get("PlanEditor.Of")} {totalEntries} {Loc.Get("PlanEditor.SkillsRemaining")}"
                    : $"{totalEntries} {Loc.Get("PlanEditor.SkillsToTrain")}",
                FontSize = FontScaleService.Body,
                Foreground = new SolidColorBrush(Color.Parse("#FFB0B0B0")),
            });

            // Finish date
            if (stats.TrainingTime > TimeSpan.Zero)
            {
                var finishDate = PlanSchedule.CompletionDate(DateTime.UtcNow, stats.TrainingTime);
                heroStack.Children.Add(new TextBlock
                {
                    Text = $"{Loc.Get("PlanEditor.Finishes")} {finishDate:MMM d, yyyy}",
                    FontSize = FontScaleService.Small,
                    Foreground = new SolidColorBrush(Color.Parse("#FF808080")),
                });
            }

            heroCard.Child = heroStack;
            SidebarContent.Children.Add(heroCard);

            // ── Cost line: SP · books · ISK ──
            int booksNeeded = stats.NotKnownSkillsCount;
            long booksCost = stats.NotKnownBooksCost;

            var costParts = new List<string>();
            costParts.Add(FormatSP(stats.TotalSkillPoints));
            if (booksNeeded > 0)
            {
                costParts.Add($"{booksNeeded} {Loc.Get("PlanEditor.Books")}");
                costParts.Add(FormatISK(booksCost));
            }

            SidebarContent.Children.Add(new TextBlock
            {
                Text = string.Join(" \u00B7 ", costParts),
                FontSize = FontScaleService.Body,
                Foreground = new SolidColorBrush(Color.Parse("#FFB0B0B0")),
                Margin = new Thickness(0, 0, 0, 8),
            });

            // ── Optimize section ──
            BuildOptimizeSection(character);

            // ── Remap budget line: how many of the year-locked remaps this plan
            // spends, and how many the character still has to spend.
            if (character != null)
            {
                int used = _viewModel.Plan?.Count(e => e.Remapping != null) ?? 0;
                int available = Math.Max(0,
                    character.RemapAvailability.AvailableAt(DateTime.UtcNow) - used);
                string remapLine = used == 0
                    ? string.Format(Loc.Get("PlanEditor.RemapsNoneFmt"), available)
                    : available == 0
                        ? string.Format(Loc.Get("PlanEditor.RemapsScheduledFmt"), used) +
                          " · " + Loc.Get("PlanEditor.RemapsAllUsed")
                        : string.Format(Loc.Get("PlanEditor.RemapsScheduledFmt"), used) +
                          " · " + string.Format(Loc.Get("PlanEditor.RemapsRemainingFmt"), available);
                SidebarContent.Children.Add(new TextBlock
                {
                    Text = remapLine,
                    FontSize = FontScaleService.Small,
                    Foreground = new SolidColorBrush(Color.Parse("#FF909090")),
                });
            }

            // ── Selected skill: the master-detail half of the schedule design.
            if (_selectedQueueItem != null)
                BuildSelectedSkillSection(_selectedQueueItem, character);

            // ── Remap line ──
            if (character != null)
            {
                AddThinDivider(Loc.Get("PlanEditor.Remap"));

                DateTime remapNow = DateTime.UtcNow;
                RemapAvailability remapState = character.RemapAvailability;
                int bonusRemaps = remapState.BonusRemaps;
                bool canRemapNow = remapState.CanRemapAt(remapNow);

                var remapLine = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                };

                if (canRemapNow)
                {
                    remapLine.Children.Add(new TextBlock
                    {
                        Text = "\u2713 " + Loc.Get("PlanEditor.AvailableNow"),
                        FontSize = FontScaleService.Body,
                        Foreground = new SolidColorBrush(Color.Parse("#FF81C784")),
                    });
                }
                else
                {
                    int daysUntil = remapState.DaysUntilTimedRemap(remapNow);
                    remapLine.Children.Add(new TextBlock
                    {
                        Text = $"\u23F0 {Loc.Get("PlanEditor.NextIn")} {daysUntil}d",
                        FontSize = FontScaleService.Body,
                        Foreground = new SolidColorBrush(Color.Parse("#FFFFD54F")),
                    });
                }

                if (bonusRemaps > 0)
                {
                    remapLine.Children.Add(new TextBlock
                    {
                        Text = "\u00B7",
                        FontSize = FontScaleService.Body,
                        Foreground = new SolidColorBrush(Color.Parse("#FF606060")),
                    });
                    remapLine.Children.Add(new TextBlock
                    {
                        Text = $"{bonusRemaps} {Loc.Get("PlanEditor.Bonus")}",
                        FontSize = FontScaleService.Body,
                        Foreground = GoldBrush,
                    });
                }

                SidebarContent.Children.Add(remapLine);

                // \u2500\u2500 Applied remap points: where each one sits + its attribute spread, and
                // the remove action. Lives HERE (state that is in effect) rather than in the
                // optimizer modal (which is for deciding).
                BuildAppliedRemapsSection();
            }
        }

        private void BuildAppliedRemapsSection()
        {
            var applied = _viewModel?.Plan?
                .Where(e => e.Remapping != null)
                .ToList();
            if (applied == null || applied.Count == 0)
                return;

            foreach (var entry in applied)
            {
                var rp = entry.Remapping;
                var block = new StackPanel { Spacing = 1, Margin = new Thickness(0, 6, 0, 0) };

                block.Children.Add(new TextBlock
                {
                    Text = "\u25C6 " + string.Format(Loc.Get("PlanEditor.RemapAt"),
                        $"{entry.Skill.LocalizedName} {Common.Models.Skill.GetRomanFromInt(entry.Level)}"),
                    FontSize = FontScaleService.Small,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = GoldBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (rp.Status == RemappingPointStatus.UpToDate)
                {
                    block.Children.Add(new TextBlock
                    {
                        Text = $"PER {rp[EveAttribute.Perception]}  WIL {rp[EveAttribute.Willpower]}  " +
                               $"INT {rp[EveAttribute.Intelligence]}  MEM {rp[EveAttribute.Memory]}  " +
                               $"CHA {rp[EveAttribute.Charisma]}",
                        FontSize = FontScaleService.Small,
                        Foreground = new SolidColorBrush(Color.Parse("#FFB0B0B0")),
                    });
                }
                SidebarContent.Children.Add(block);
            }

            var removeBtn = new Button
            {
                Content = Loc.Get("Optimizer.ResetRemaps"),
                FontSize = FontScaleService.Small,
                Padding = new Thickness(10, 4),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(0, 6, 0, 0),
            };
            ToolTip.SetTip(removeBtn, Loc.Get("Optimizer.ResetRemapsTip"));
            removeBtn.Click += (_, _) =>
            {
                if (_viewModel?.Plan == null) return;
                Common.Services.RemapPlanningService.ClearRemaps(_viewModel.Plan);
                _viewModel.UpdateDisplayPlan();
                Refresh();
                BuildSidebarContent();
                UpdateParentStatusBar();
            };
            SidebarContent.Children.Add(removeBtn);
        }

        private void BuildOptimizeSection(Character? character)
        {
            // ── State: Calculating ──
            if (_optimizerVm?.IsCalculating == true)
            {
                SidebarContent.Children.Add(new TextBlock
                {
                    Text = Loc.Get("Plan.Analyzing"),
                    FontSize = FontScaleService.Body,
                    Foreground = GoldBrush,
                    Margin = new Thickness(0, 4, 0, 0),
                });
                return;
            }

            // ── State: Has results ──
            if (_optimizerVm?.HasResults == true)
            {
                var savings = _optimizerVm.TimeSaved;
                bool hasSavings = savings > TimeSpan.Zero;

                var attrs = new[]
                {
                    EveAttribute.Perception, EveAttribute.Memory,
                    EveAttribute.Willpower, EveAttribute.Intelligence, EveAttribute.Charisma
                };

                // Compact result line: 47d -> 38d, -9d 4h
                var resultLine = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Margin = new Thickness(0, 2, 0, 0),
                };

                resultLine.Children.Add(new TextBlock
                {
                    Text = FormatTimeCompact(_optimizerVm.CurrentDuration),
                    FontSize = FontScaleService.Subheading,
                    Foreground = new SolidColorBrush(Color.Parse("#FF909090")),
                    VerticalAlignment = VerticalAlignment.Center,
                });

                if (hasSavings || _optimizerVm.IsManuallyEdited)
                {
                    resultLine.Children.Add(new TextBlock
                    {
                        Text = "\u2192",
                        FontSize = FontScaleService.Body,
                        Foreground = new SolidColorBrush(Color.Parse("#FF606060")),
                        VerticalAlignment = VerticalAlignment.Center,
                    });

                    resultLine.Children.Add(new TextBlock
                    {
                        Text = FormatTimeCompact(_optimizerVm.OptimalDuration),
                        FontSize = FontScaleService.Subheading,
                        FontWeight = FontWeight.Bold,
                        Foreground = hasSavings
                            ? new SolidColorBrush(Color.Parse("#FF81C784"))
                            : new SolidColorBrush(Color.Parse("#FF909090")),
                        VerticalAlignment = VerticalAlignment.Center,
                    });

                    if (hasSavings)
                    {
                        resultLine.Children.Add(new TextBlock
                        {
                            Text = $"\u2713 -{FormatTimeCompact(savings)}",
                            FontSize = FontScaleService.Body,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = new SolidColorBrush(Color.Parse("#FF81C784")),
                            VerticalAlignment = VerticalAlignment.Center,
                        });
                    }
                }
                else
                {
                    resultLine.Children.Add(new TextBlock
                    {
                        Text = "\u2713 " + Loc.Get("Plan.AlreadyOptimal"),
                        FontSize = FontScaleService.Body,
                        Foreground = GoldBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                }

                SidebarContent.Children.Add(resultLine);

                if (hasSavings || _optimizerVm.IsManuallyEdited)
                {
                    // Current attributes line
                    var currentParts = new List<string>();
                    foreach (var attr in attrs)
                        currentParts.Add($"{GetAttributeShortName(attr)} {_optimizerVm.GetCurrent(attr)}");

                    SidebarContent.Children.Add(new TextBlock
                    {
                        Text = Loc.Get("Plan.Current") + " " + string.Join("  ", currentParts),
                        FontSize = FontScaleService.Small,
                        Foreground = new SolidColorBrush(Color.Parse("#FF707070")),
                        Margin = new Thickness(0, 6, 0, 0),
                    });

                    // Guidance text
                    SidebarContent.Children.Add(new TextBlock
                    {
                        Text = hasSavings
                            ? string.Format(Loc.Get("Plan.RemapTo"), FormatTimeCompact(savings))
                            : Loc.Get("Plan.ChangeAttrsTo"),
                        FontSize = FontScaleService.Small,
                        Foreground = hasSavings
                            ? new SolidColorBrush(Color.Parse("#FF81C784"))
                            : new SolidColorBrush(Color.Parse("#FFB0B0B0")),
                        Margin = new Thickness(0, 4, 0, 2),
                    });

                    // Target attributes — show each with current→optimal for changed ones
                    foreach (var attr in attrs)
                    {
                        int current = _optimizerVm.GetCurrent(attr);
                        int optimal = _optimizerVm.GetOptimal(attr);
                        int delta = optimal - current;
                        bool changed = delta != 0;

                        var row = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 4,
                            Margin = new Thickness(4, 1, 0, 0),
                        };

                        row.Children.Add(new TextBlock
                        {
                            Text = GetAttributeShortName(attr),
                            FontSize = FontScaleService.Body,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = GetAttributeBrush(attr),
                            Width = 30,
                        });

                        if (changed)
                        {
                            row.Children.Add(new TextBlock
                            {
                                Text = current.ToString(),
                                FontSize = FontScaleService.Body,
                                Foreground = new SolidColorBrush(Color.Parse("#FF707070")),
                                VerticalAlignment = VerticalAlignment.Center,
                            });
                            row.Children.Add(new TextBlock
                            {
                                Text = "\u2192",
                                FontSize = FontScaleService.Small,
                                Foreground = new SolidColorBrush(Color.Parse("#FF505050")),
                                VerticalAlignment = VerticalAlignment.Center,
                            });
                            row.Children.Add(new TextBlock
                            {
                                Text = optimal.ToString(),
                                FontSize = FontScaleService.Body,
                                FontWeight = FontWeight.Bold,
                                Foreground = new SolidColorBrush(Color.Parse("#FFF0F0F0")),
                                VerticalAlignment = VerticalAlignment.Center,
                            });

                            string sign = delta > 0 ? "+" : "";
                            row.Children.Add(new TextBlock
                            {
                                Text = $"({sign}{delta})",
                                FontSize = FontScaleService.Small,
                                Foreground = delta > 0
                                    ? new SolidColorBrush(Color.Parse("#FF81C784"))
                                    : new SolidColorBrush(Color.Parse("#FFCF6679")),
                                VerticalAlignment = VerticalAlignment.Center,
                            });
                        }
                        else
                        {
                            row.Children.Add(new TextBlock
                            {
                                Text = optimal.ToString(),
                                FontSize = FontScaleService.Body,
                                Foreground = new SolidColorBrush(Color.Parse("#FF505050")),
                                VerticalAlignment = VerticalAlignment.Center,
                            });
                        }

                        SidebarContent.Children.Add(row);
                    }

                    // Top improved skills (up to 3)
                    if (_optimizerVm.SkillImpacts.Count > 0)
                    {
                        var topSkills = _optimizerVm.SkillImpacts
                            .Where(s => s.TimeSaved > TimeSpan.Zero)
                            .Take(3)
                            .ToList();

                        if (topSkills.Count > 0)
                        {
                            SidebarContent.Children.Add(new TextBlock
                            {
                                Text = Loc.Get("PlanEditor.TopImproved"),
                                FontSize = FontScaleService.Small,
                                Foreground = new SolidColorBrush(Color.Parse("#FF707070")),
                                Margin = new Thickness(0, 4, 0, 2),
                            });

                            foreach (var skill in topSkills)
                            {
                                SidebarContent.Children.Add(new TextBlock
                                {
                                    Text = $"\u00B7 {skill.SkillName} {RomanNumeral(skill.Level)} \u2014 {FormatTimeCompact(skill.TimeSaved)} faster",
                                    FontSize = FontScaleService.Small,
                                    Foreground = new SolidColorBrush(Color.Parse("#FFB0B0B0")),
                                    TextTrimming = TextTrimming.CharacterEllipsis,
                                    Margin = new Thickness(4, 1, 0, 0),
                                });
                            }
                        }
                    }
                }

                // Re-analyze button
                var rerunBtn = new Button
                {
                    Content = "\u21BB " + Loc.Get("PlanEditor.Reanalyze"),
                    FontSize = FontScaleService.Small,
                    Padding = new Thickness(8, 3),
                    CornerRadius = new CornerRadius(12),
                    Margin = new Thickness(0, 6, 0, 0),
                };
                rerunBtn.Click += OnRerunOptimization;
                SidebarContent.Children.Add(rerunBtn);

                // ── Advanced: manual attribute adjustment ──
                var advToggle = new Button
                {
                    Content = _showAdvanced
                        ? Loc.Get("PlanEditor.HideManualAdjust") + " \u25B4"
                        : Loc.Get("PlanEditor.AdjustManually") + " \u25BE",
                    FontSize = FontScaleService.Small,
                    Padding = new Thickness(8, 3),
                    CornerRadius = new CornerRadius(12),
                    Background = Brushes.Transparent,
                    Foreground = new SolidColorBrush(Color.Parse("#FF808080")),
                    Margin = new Thickness(0, 4, 0, 0),
                };
                advToggle.Click += (_, _) =>
                {
                    _showAdvanced = !_showAdvanced;
                    BuildSidebarContent();
                };
                SidebarContent.Children.Add(advToggle);

                if (_showAdvanced)
                    BuildAdvancedAttributeSection();

                return;
            }

            // ── State: Error ──
            if (_optimizerVm != null && !string.IsNullOrEmpty(_optimizerVm.ErrorMessage))
            {
                SidebarContent.Children.Add(new TextBlock
                {
                    Text = _optimizerVm.ErrorMessage,
                    FontSize = FontScaleService.Small,
                    Foreground = new SolidColorBrush(Color.Parse("#FFCF6679")),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 4),
                });

                var retryBtn = new Button
                {
                    Content = Loc.Get("AddChar.TryAgain"),
                    FontSize = FontScaleService.Small,
                    Padding = new Thickness(8, 3),
                    CornerRadius = new CornerRadius(12),
                };
                retryBtn.Click += OnRerunOptimization;
                SidebarContent.Children.Add(retryBtn);
                return;
            }

            // ── State: Not yet run ──
            // Once the plan carries remap points, "Optimize Plan" is the wrong verb:
            // the work is done and the button becomes a review.
            bool hasRemapPoints = _viewModel?.Plan?.Any(e => e.Remapping != null) == true;
            var optimizeBtn = new Button
            {
                Content = hasRemapPoints
                    ? Codicon.IconText(Codicon.Graph,
                        Loc.Get("PlanEditor.ReviewOptimization"), FontScaleService.Body)
                    : Codicon.IconText(Codicon.Wand,
                        Loc.Get("PlanEditor.OptimizePlan"), FontScaleService.Body),
                FontSize = FontScaleService.Body,
                Padding = new Thickness(10, 5),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(0, 2, 0, 0),
            };
            optimizeBtn.Click += (_, _) => OpenOptimizeWindow();
            SidebarContent.Children.Add(optimizeBtn);
        }

        /// <summary>
        /// Opens the dedicated Optimize Attributes window (Issue #71). All remap analysis
        /// and application happens there atomically; the editor refreshes once on Apply.
        /// </summary>
        private async void OpenOptimizeWindow()
        {
            try
            {
                if (_viewModel?.Plan == null || _viewModel.Character is not Character character)
                    return;

                var window = new Dialogs.OptimizeAttributesWindow();
                // Analyze the DISPLAY plan (the sorted order shown in the panel — training
                // order changes total time), apply to the REAL plan.
                BasePlan analysisPlan = _viewModel.DisplayPlan != null
                    ? _viewModel.DisplayPlan : _viewModel.Plan;
                window.Initialize(analysisPlan, _viewModel.Plan, character);
                window.Applied += () =>
                {
                    // Apply may have reordered the plan and reset its saved sort —
                    // mirror the reset in the VM and sort UI so the optimized order
                    // is not re-sorted away.
                    if (_viewModel != null)
                    {
                        _viewModel.ToggleSortColumn(PlanEntrySort.None);
                        _viewModel.GroupByPriority = false;
                    }
                    QueueListControl.GroupByAttribute = false;
                    GroupByAttrBtn.Content = Loc.Get("Plan.GroupByAttr");
                    QueueListControl.GroupByPriority = false;
                    GroupByPriorityBtn.Content = Loc.Get("Plan.GroupByPriority");
                    _viewModel?.UpdateDisplayPlan();
                    Refresh();
                    BuildSidebarContent();
                    UpdateParentStatusBar();
                };

                var owner = TopLevel.GetTopLevel(this) as Window;
                if (owner != null)
                    await window.ShowDialog(owner);
                else
                    window.Show();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error opening optimizer window: {ex}");
            }
        }

        private void BuildAdvancedAttributeSection()
        {
            if (_optimizerVm == null) return;

            var attrs = new[]
            {
                EveAttribute.Perception, EveAttribute.Memory,
                EveAttribute.Willpower, EveAttribute.Intelligence, EveAttribute.Charisma
            };

            AddThinDivider("Manual adjustment");

            // Live training time display
            var durationLine = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(0, 0, 0, 4),
            };

            if (_optimizerVm.IsManuallyEdited)
            {
                var manualTime = _optimizerVm.ManualDuration;
                var currentTime = _optimizerVm.CurrentDuration;
                var diff = currentTime - manualTime;

                durationLine.Children.Add(new TextBlock
                {
                    Text = FormatTimeCompact(manualTime),
                    FontSize = FontScaleService.Heading,
                    FontWeight = FontWeight.Bold,
                    Foreground = diff > TimeSpan.Zero
                        ? new SolidColorBrush(Color.Parse("#FF81C784"))
                        : diff < TimeSpan.Zero
                            ? new SolidColorBrush(Color.Parse("#FFCF6679"))
                            : new SolidColorBrush(Color.Parse("#FFF0F0F0")),
                });

                if (diff > TimeSpan.Zero)
                {
                    durationLine.Children.Add(new TextBlock
                    {
                        Text = $"(-{FormatTimeCompact(diff)})",
                        FontSize = FontScaleService.Body,
                        Foreground = new SolidColorBrush(Color.Parse("#FF81C784")),
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(0, 0, 0, 1),
                    });
                }
                else if (diff < TimeSpan.Zero)
                {
                    durationLine.Children.Add(new TextBlock
                    {
                        Text = $"(+{FormatTimeCompact(diff.Negate())})",
                        FontSize = FontScaleService.Body,
                        Foreground = new SolidColorBrush(Color.Parse("#FFCF6679")),
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(0, 0, 0, 1),
                    });
                }

                // vs current label
                durationLine.Children.Add(new TextBlock
                {
                    Text = $"vs {FormatTimeCompact(currentTime)}",
                    FontSize = FontScaleService.Small,
                    Foreground = new SolidColorBrush(Color.Parse("#FF606060")),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 1),
                });
            }
            else
            {
                durationLine.Children.Add(new TextBlock
                {
                    Text = Loc.Get("PlanEditor.DragTimeImpact"),
                    FontSize = FontScaleService.Small,
                    Foreground = new SolidColorBrush(Color.Parse("#FF606060")),
                });
            }

            SidebarContent.Children.Add(durationLine);

            // Unassigned points warning
            int unassigned = _optimizerVm.UnassignedPoints;
            if (unassigned > 0)
            {
                SidebarContent.Children.Add(new TextBlock
                {
                    Text = $"\u26A0 {unassigned} point{(unassigned != 1 ? "s" : "")} unassigned",
                    FontSize = FontScaleService.Small,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#FFFFD54F")),
                    Margin = new Thickness(0, 0, 0, 4),
                });
            }

            // Attribute rows: [−] NAME val [bar] [+]
            foreach (var attr in attrs)
            {
                int remappable = _optimizerVm.GetRemappable(attr);
                int basePoints = 17; // EveConstants.CharacterBaseAttributePoints
                int totalBase = basePoints + remappable;
                int implantBonus = _optimizerVm.GetImplantBonus(attr);
                int effective = totalBase + implantBonus;
                int optimalVal = _optimizerVm.GetOptimal(attr);
                bool isOptimal = totalBase == optimalVal;

                var row = new Grid
                {
                    ColumnDefinitions = ColumnDefinitions.Parse("Auto,30,Auto,*,Auto"),
                    Margin = new Thickness(0, 2),
                };

                // [-] button
                var decBtn = new Button
                {
                    Content = "\u2212",
                    FontSize = FontScaleService.Small,
                    Width = 20,
                    Height = 20,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(10),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    IsEnabled = _optimizerVm.CanDecrement(attr),
                };
                var capturedAttr = attr;
                decBtn.Click += (_, _) =>
                {
                    _optimizerVm?.AdjustAttribute(capturedAttr, -1);
                    BuildSidebarContent();
                };
                Grid.SetColumn(decBtn, 0);
                row.Children.Add(decBtn);

                // Attribute name + value
                var label = new TextBlock
                {
                    Text = $"{GetAttributeShortName(attr)} {effective}",
                    FontSize = FontScaleService.Body,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = isOptimal
                        ? GetAttributeBrush(attr)
                        : new SolidColorBrush(Color.Parse("#FFF0F0F0")),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                if (implantBonus > 0)
                    ToolTip.SetTip(label, $"Base {totalBase} + {implantBonus} implant = {effective}");
                Grid.SetColumn(label, 1);
                row.Children.Add(label);

                // Spacer
                Grid.SetColumn(new Border { Width = 4 }, 2);
                row.Children.Add(new Border { Width = 4 });
                Grid.SetColumn(row.Children[^1], 2);

                // Colored bar
                double maxBarWidth = 140;
                double barFraction = remappable / 10.0;

                var barContainer = new Panel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0),
                };
                barContainer.Children.Add(new Border
                {
                    Width = maxBarWidth,
                    Height = 8,
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Color.Parse("#FF252535")),
                    HorizontalAlignment = HorizontalAlignment.Left,
                });
                barContainer.Children.Add(new Border
                {
                    Width = Math.Max(0, barFraction * maxBarWidth),
                    Height = 8,
                    CornerRadius = new CornerRadius(4),
                    Background = GetAttributeBrush(attr),
                    HorizontalAlignment = HorizontalAlignment.Left,
                });
                Grid.SetColumn(barContainer, 3);
                row.Children.Add(barContainer);

                // [+] button
                var incBtn = new Button
                {
                    Content = "+",
                    FontSize = FontScaleService.Small,
                    Width = 20,
                    Height = 20,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(10),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    IsEnabled = _optimizerVm.CanIncrement(attr),
                };
                incBtn.Click += (_, _) =>
                {
                    _optimizerVm?.AdjustAttribute(capturedAttr, +1);
                    BuildSidebarContent();
                };
                Grid.SetColumn(incBtn, 4);
                row.Children.Add(incBtn);

                SidebarContent.Children.Add(row);
            }

            // Reset buttons
            var resetRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(0, 6, 0, 0),
            };

            var resetOptBtn = new Button
            {
                Content = Loc.Get("PlanEditor.ResetToOptimal"),
                FontSize = FontScaleService.Caption,
                Padding = new Thickness(6, 2),
                CornerRadius = new CornerRadius(10),
            };
            resetOptBtn.Click += (_, _) =>
            {
                _optimizerVm?.ResetToOptimal();
                BuildSidebarContent();
            };
            resetRow.Children.Add(resetOptBtn);

            var resetCurBtn = new Button
            {
                Content = Loc.Get("PlanEditor.ResetToCurrent"),
                FontSize = FontScaleService.Caption,
                Padding = new Thickness(6, 2),
                CornerRadius = new CornerRadius(10),
            };
            resetCurBtn.Click += (_, _) =>
            {
                _optimizerVm?.ResetToCurrent();
                BuildSidebarContent();
            };
            resetRow.Children.Add(resetCurBtn);

            SidebarContent.Children.Add(resetRow);
        }

        private void AddThinDivider(string label, string? description = null)
        {
            var dividerPanel = new DockPanel { Margin = new Thickness(0, 8, 0, 4) };

            dividerPanel.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = FontScaleService.Small,
                Foreground = new SolidColorBrush(Color.Parse("#FF707070")),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            });
            DockPanel.SetDock(dividerPanel.Children[0], Dock.Left);

            dividerPanel.Children.Add(new Border
            {
                Height = 1,
                Background = new SolidColorBrush(Color.Parse("#FF404050")),
                VerticalAlignment = VerticalAlignment.Center,
            });

            SidebarContent.Children.Add(dividerPanel);

            if (!string.IsNullOrEmpty(description))
            {
                SidebarContent.Children.Add(new TextBlock
                {
                    Text = description,
                    FontSize = FontScaleService.Caption,
                    Foreground = new SolidColorBrush(Color.Parse("#FF585868")),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 2),
                });
            }
        }

        private static string FormatTimeCompact(TimeSpan time)
            => TimeFormatHelper.Format(time, DurationStyle.Compact);

        private void OnRerunOptimization(object? sender, RoutedEventArgs e)
        {
            if (_optimizerVm != null && _viewModel != null)
            {
                _optimizerVm.ClearResults();

                var plan = _viewModel.Plan;
                var character = _viewModel.Character;
                if (plan != null && character != null)
                {
                    // Auto-detect: if plan has manual remap points, use RemappingPoints strategy
                    var entries = plan.ToArray();
                    bool hasRemapPoints = entries.Any(e2 => e2.Remapping != null);
                    var strategy = hasRemapPoints
                        ? AttributeOptimizationStrategy.RemappingPoints
                        : AttributeOptimizationStrategy.OneYearPlan;
                    _optimizerVm.RunOptimization(plan, character, strategy);
                }
            }
            BuildSidebarContent();
        }

        #endregion

        #region Add Tab

        private void BuildAddPanel()
        {
            SidebarContent.Children.Add(new TextBlock
            {
                Text = Loc.Get("PlanEditor.BrowseAddSkills"),
                FontSize = FontScaleService.Small,
                Foreground = new SolidColorBrush(Color.Parse("#FF707070")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6),
            });

            SidebarContent.Children.Add(new TextBlock
            {
                Text = Loc.Get("PlanEditor.UseTabsToAdd"),
                FontSize = FontScaleService.Small,
                Foreground = new SolidColorBrush(Color.Parse("#FF909090")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            });

            var addBtn = new Button
            {
                Content = Loc.Get("PlanEditor.AddSkills"),
                FontSize = FontScaleService.Body,
                Padding = new Thickness(10, 4),
                CornerRadius = new CornerRadius(12),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            addBtn.Click += OnAddSkills;
            SidebarContent.Children.Add(addBtn);
        }

        #endregion

        #endregion

        #region Stats

        private void UpdateStatsHeader()
        {
            if (_viewModel == null) return;

            var stats = _viewModel.PlanStats;
            SkillCountText.Text = $"{_viewModel.EntryCount} {Loc.Get("PlanEditor.Skills")} \u00B7 {stats.UniqueSkillsCount} {Loc.Get("PlanEditor.Unique")}";
            // The band's headline number: poster-sized through the scale service so
            // the 80\u2013150% font setting still applies (no hardcoded sizes).
            TrainingTimeText.FontSize = FontScaleService.Title * 1.25;
            TrainingTimeText.Text = FormatTime(stats.TrainingTime);
            UpdateOptimizedBadge();
            TotalSpText.Text = FormatSP(stats.TotalSkillPoints);

            if (stats.TrainingTime > TimeSpan.Zero)
            {
                var finishDate = PlanSchedule.CompletionDate(DateTime.UtcNow, stats.TrainingTime);
                FinishDateText.Text = $"{Loc.Get("PlanEditor.Finishes")} {finishDate:yyyy-MM-dd}";
            }
            else
            {
                FinishDateText.Text = string.Empty;
            }

            Character? character = _viewModel.Character;
            long characterSP = (character as Character)?.SkillPoints ?? 0;
            long missingSP = stats.TotalSkillPoints;
            if (missingSP > 0 && characterSP > 0)
            {
                int spPerInjector = SkillInjectors.SkillPointsPerLargeInjector(characterSP);
                int injectorCount = (int)Math.Ceiling((double)missingSP / spPerInjector);
                double costBillions = injectorCount * 0.9;
                InjectorText.Text = $"~{injectorCount} {Loc.Get("PlanEditor.Injectors")} (~{costBillions:F1}B {Loc.Get("Eve.ISK")})";
            }
            else
            {
                InjectorText.Text = string.Empty;
            }
        }

        private int _badgeVersion;

        /// <summary>
        /// The band's live optimization verdict: runs the remap DP off the UI thread
        /// (debounced — every plan edit calls the stats refresh) and reports either
        /// "Optimized" or "save X" — clickable straight into the optimizer.
        /// </summary>
        private async void UpdateOptimizedBadge()
        {
            int version = ++_badgeVersion;
            try
            {
                if (_viewModel?.Plan == null || _viewModel.EntryCount == 0 ||
                    _viewModel.Character is not Character character)
                {
                    OptimizedBadge.IsVisible = false;
                    return;
                }
                await System.Threading.Tasks.Task.Delay(700);
                if (version != _badgeVersion) return;

                int budget = character.RemapAvailability.PlanningBudgetAt(DateTime.UtcNow);
                BasePlan analysisPlan = _viewModel.DisplayPlan != null
                    ? _viewModel.DisplayPlan : _viewModel.Plan;
                // Judge the plan in the terms it was optimized FOR: an Omega
                // what-if applied on an Alpha character is verdict-checked under
                // Omega rates and labeled Omega.
                AccountStatusMode? cloneOverride = null;
                if (Enum.TryParse<AccountStatusMode>(
                        _viewModel.Plan.OptimizedForClone, out var recorded))
                    cloneOverride = recorded;
                var proposal = await System.Threading.Tasks.Task.Run(() =>
                    RemapPlanningService.ProposeAtAttributeBoundaries(
                        analysisPlan, budget, cloneOverride: cloneOverride));
                if (version != _badgeVersion) return;

                // Name the clone the numbers were computed for -- As-is vs Alpha vs
                // Omega changes every duration, and an unlabeled verdict left users
                // unable to explain the difference.
                string clone = cloneOverride?.ToString()
                    ?? character.EffectiveCharacterStatus.ToString();
                if (RemapAdvisor.IsWorthwhile(proposal.TimeSaved))
                {
                    OptimizedBadge.Content = string.Format(
                        Loc.Get("PlanEditor.CouldSaveCloneFmt"),
                        FormatTime(proposal.TimeSaved), clone);
                    OptimizedBadge.Foreground = GoldBrush;
                }
                else
                {
                    OptimizedBadge.Content = "✓ " + string.Format(
                        Loc.Get("PlanEditor.OptimizedCloneFmt"), clone);
                    OptimizedBadge.Foreground =
                        (IBrush)Application.Current!.FindResource("EveSuccessGreenBrush")!;
                }
                OptimizedBadge.IsVisible = true;
            }
            catch (Exception ex)
            {
                AppServices.TraceService?.Trace($"PlanEditor: badge check failed: {ex.Message}");
                if (version == _badgeVersion)
                    OptimizedBadge.IsVisible = false;
            }
        }

        private void OnOptimizedBadgeClick(object? sender, RoutedEventArgs e) =>
            OpenOptimizeWindow();

        private static string FormatSP(long sp)
        {
            if (sp >= 1_000_000) return $"{sp / 1_000_000.0:F1}M SP";
            if (sp >= 1_000) return $"{sp / 1_000.0:F0}K SP";
            return $"{sp:N0} SP";
        }

        private static string FormatISK(long isk)
        {
            if (isk >= 1_000_000_000) return $"{isk / 1_000_000_000.0:F1}B ISK";
            if (isk >= 1_000_000) return $"{isk / 1_000_000.0:F1}M ISK";
            if (isk >= 1_000) return $"{isk / 1_000.0:F0}K ISK";
            return $"{isk:N0} ISK";
        }

        #endregion

        #region Status Helpers

        private static PlanEntryStatus DetermineStatus(PlanEntry entry, Character? character)
        {
            if (character == null)
                return PlanEntryStatus.Missing;

            Skill? charSkill = entry.CharacterSkill;
            if (charSkill == null)
                return PlanEntryStatus.Missing;

            if (charSkill.IsTraining && charSkill.Level + 1 == entry.Level)
                return PlanEntryStatus.Training;

            if (charSkill.Level >= entry.Level)
                return PlanEntryStatus.Trained;

            return PlanEntryStatus.Missing;
        }

        #endregion

        #region Add Skills

        private void OnAddSkills(object? sender, RoutedEventArgs e)
        {
            if (PlanEditorWindow.For(this) is { } window)
            {
                window.SwitchToSkillBrowser();
            }
        }

        #endregion

        #region Optimizer

        /// <summary>
        /// Ensures the optimizer has been created and a run has started.
        /// Safe to call multiple times — won't re-run if results are already available
        /// or a calculation is in progress.
        /// </summary>
        private void EnsureOptimizationRun()
        {
            if (_viewModel == null) return;

            if (_optimizerVm == null)
            {
                _optimizerVm = new PlanOptimizerViewModel();
                _optimizerVm.PropertyChanged += OnOptimizerPropertyChanged;
            }

            // Don't re-run if already calculating or has fresh results
            if (_optimizerVm.IsCalculating || _optimizerVm.HasResults)
                return;

            _optimizerVm.ErrorMessage = "";

            var plan = _viewModel.Plan;
            var character = _viewModel.Character;
            if (plan != null && character != null)
            {
                // Auto-detect: if plan has manual remap points, use RemappingPoints strategy
                var entries = plan.ToArray();
                bool hasRemapPoints = entries.Any(e => e.Remapping != null);
                var strategy = hasRemapPoints
                    ? AttributeOptimizationStrategy.RemappingPoints
                    : AttributeOptimizationStrategy.OneYearPlan;
                _optimizerVm.RunOptimization(plan, character, strategy);
            }
        }

        private void OnOptimizerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PlanOptimizerViewModel.IsCalculating)
                or nameof(PlanOptimizerViewModel.HasResults)
                or nameof(PlanOptimizerViewModel.ErrorMessage))
            {
                global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    // Refresh skill list so remap dividers update from "not computed" to computed
                    if (e.PropertyName is nameof(PlanOptimizerViewModel.HasResults))
                        Refresh();

                    if (_activeSidebarTab is "Plan")
                        BuildSidebarContent();
                });
            }
        }

        #endregion

        #region Copy

        private void OnCopyClick(object? sender, RoutedEventArgs e)
        {
            CopyPlanToClipboard();
        }

        private void OnGroupByAttribute(object? sender, RoutedEventArgs e)
        {
            if (_viewModel == null) return;

            bool wasActive = _viewModel.SortCriteria == PlanEntrySort.PrimaryAttribute
                && _viewModel.SortOrder != ThreeStateSortOrder.None;

            if (wasActive)
            {
                // Turn off — back to manual order
                _viewModel.ToggleSortColumn(PlanEntrySort.None);
            }
            else
            {
                // Turn on — group by attribute (ascending only)
                _viewModel.SortCriteria = PlanEntrySort.PrimaryAttribute;
                _viewModel.SortOrder = ThreeStateSortOrder.Ascending;
                _viewModel.Plan.SortingPreferences.Criteria = PlanEntrySort.PrimaryAttribute;
                _viewModel.Plan.SortingPreferences.Order = ThreeStateSortOrder.Ascending;
                _viewModel.UpdateDisplayPlan();
            }

            bool active = !wasActive;
            if (sender is Button btn)
                btn.Content = active ? Loc.Get("Plan.GroupedByAttr") : Loc.Get("Plan.GroupByAttr");
            QueueListControl.GroupByAttribute = active;
            Refresh();
        }

        private void OnGroupByPriority(object? sender, RoutedEventArgs e)
        {
            if (_viewModel == null) return;

            // The VM setter syncs the plan's saved sorting preferences and rebuilds
            // the display plan; RefreshQueueList picks the state up from the VM.
            _viewModel.GroupByPriority = !_viewModel.GroupByPriority;
            Refresh();
        }

        private async void CopyPlanToClipboard()
        {
            try
            {
                if (_viewModel?.Plan == null) return;

                if (AppServices.ClipboardService != null)
                    await AppServices.ClipboardService.SetTextAsync(_viewModel.ExportAsGameText());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Copy failed: {ex.Message}");
            }
        }

        #endregion

        #region Context Menu Actions

        private void OnChangePriorityItem(PlanEntryDisplayItem item, int newPriority)
        {
            if (_viewModel?.Plan == null) return;

            var plan = _viewModel.Plan;
            var entry = plan.FirstOrDefault(pe =>
                pe.Skill == item.Entry.Skill && pe.Level == item.Entry.Level);
            if (entry == null || entry.Priority == newPriority) return;

            // The model validates consistency: a prerequisite may never sit at lower
            // priority than a skill that depends on it. When the plain set would break
            // that, fall through to the fixing variant, which pulls the prerequisites
            // along -- that's what raising a skill's priority MEANS.
            if (!_viewModel.TrySetPriority(new[] { entry }, newPriority))
                _viewModel.SetPriority(new[] { entry }, newPriority);

            _viewModel.UpdateDisplayPlan();
            Refresh();
            BuildSidebarContent();
            UpdateParentStatusBar();
        }

        private void RemoveItem(PlanEntryDisplayItem item)
        {
            if (_viewModel?.Plan == null) return;

            var plan = _viewModel.Plan;
            var planEntry = plan.GetEntry(item.Entry.Skill, item.Entry.Level);
            if (planEntry != null)
            {
                var op = plan.TryRemoveSet(new[] { planEntry });
                op.Perform();
            }

            _viewModel.UpdateDisplayPlan();
            Refresh();
            BuildSidebarContent();
            UpdateParentStatusBar();
        }

        private void RemoveEntries(IReadOnlyList<PlanEntry> entries)
        {
            if (_viewModel?.Plan == null || entries.Count == 0) return;

            var plan = _viewModel.Plan;
            // Re-resolve against the live plan by (skill, level) identity — the selected entries come
            // from the queue VM's snapshot, which may not be the same instances the plan holds.
            var planEntries = entries
                .Select(e => plan.GetEntry(e.Skill, e.Level))
                .Where(e => e != null)
                .ToList();

            if (planEntries.Count > 0)
            {
                var op = plan.TryRemoveSet(planEntries);
                op.Perform();
            }

            _viewModel.UpdateDisplayPlan();
            Refresh();
            BuildSidebarContent();
            UpdateParentStatusBar();
        }

        #endregion

        #region Move Operations

        private int FindEntryIndexInDisplayPlan(PlanEntryDisplayItem item)
        {
            if (_viewModel?.DisplayPlan == null) return -1;

            var displayEntries = _viewModel.DisplayPlan.ToArray();
            for (int i = 0; i < displayEntries.Length; i++)
            {
                if (displayEntries[i] == item.Entry)
                    return i;
            }
            return -1;
        }

        private void OnMoveItemUp(object? sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not PlanEntryDisplayItem item) return;
            MoveItemUp(item);
            e.Handled = true;
        }

        private void OnMoveItemDown(object? sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not PlanEntryDisplayItem item) return;
            MoveItemDown(item);
            e.Handled = true;
        }

        private void MoveItemUp(PlanEntryDisplayItem item)
        {
            if (_viewModel == null) return;
            int index = FindEntryIndexInDisplayPlan(item);
            if (index <= 0) return;

            _recentlyMovedKeys = new HashSet<string> { $"{item.Entry.Skill.ID}_{item.Entry.Level}" };
            _viewModel.MoveSelectedUp(new List<int> { index });
            _viewModel.UpdateDisplayPlan();
            Refresh();
            UpdateParentStatusBar();
        }

        private void MoveItemDown(PlanEntryDisplayItem item)
        {
            if (_viewModel == null) return;
            int index = FindEntryIndexInDisplayPlan(item);
            if (index < 0) return;

            var displayEntries = _viewModel.DisplayPlan!.ToArray();
            if (index >= displayEntries.Length - 1) return;

            _recentlyMovedKeys = new HashSet<string> { $"{item.Entry.Skill.ID}_{item.Entry.Level}" };
            _viewModel.MoveSelectedDown(new List<int> { index });
            _viewModel.UpdateDisplayPlan();
            Refresh();
            UpdateParentStatusBar();
        }

        internal void MoveSelectionUp()
        {
            // Queue mode: use the queue control's actual selection
            if (QueueListControl.IsVisible && _queueVm != null)
            {
                var indices = QueueListControl.GetSelectedIndicesSorted();
                if (indices.Count == 0 || indices[0] <= 0) return;

                int insertBefore = indices[0] - 1;
                if (_queueVm.CanMove(indices, insertBefore))
                {
                    var newIndices = _queueVm.PerformMove(indices, insertBefore);
                    QueueListControl.SetSelection(newIndices);
                    QueueListControl.Rebuild();
                }
                return;
            }

            if (_currentEntryItems == null || _currentEntryItems.Count == 0) return;
            var item = _currentEntryItems.FirstOrDefault(e => e.CanMoveUp);
            if (item != null) MoveItemUp(item);
        }

        internal void MoveSelectionDown()
        {
            if (QueueListControl.IsVisible && _queueVm != null)
            {
                var indices = QueueListControl.GetSelectedIndicesSorted();
                if (indices.Count == 0) return;

                int insertAfter = indices[indices.Count - 1] + 2;
                if (insertAfter > _queueVm.Items.Count) return;

                if (_queueVm.CanMove(indices, insertAfter))
                {
                    var newIndices = _queueVm.PerformMove(indices, insertAfter);
                    QueueListControl.SetSelection(newIndices);
                    QueueListControl.Rebuild();
                }
                return;
            }

            if (_currentEntryItems == null || _currentEntryItems.Count == 0) return;
            var item = _currentEntryItems.LastOrDefault(e => e.CanMoveDown);
            if (item != null) MoveItemDown(item);
        }

        internal void DeleteSelected()
        {
            // Queue mode: delete the entries the user actually selected, mirroring MoveSelectionUp/Down.
            // Previously this deleted _currentEntryItems.FirstOrDefault() — always the top row — which
            // removed the wrong skill (and its dependents via the cascade). (Issue #80)
            if (QueueListControl.IsVisible && _queueVm != null)
            {
                var indices = QueueListControl.GetSelectedIndicesSorted();
                if (indices.Count == 0) return;

                var entries = indices
                    .Where(i => i >= 0 && i < _queueVm.Items.Count)
                    .Select(i => _queueVm.Items[i].Entry)
                    .Where(entry => entry != null)
                    .ToList();
                if (entries.Count > 0) RemoveEntries(entries);
                return;
            }

            // Legacy display path (no queue selection model): fall back to the first entry.
            if (_currentEntryItems == null || _currentEntryItems.Count == 0) return;
            var item = _currentEntryItems.FirstOrDefault();
            if (item != null) RemoveItem(item);
        }

        #endregion

        #region Helpers

        private void UpdateParentStatusBar()
        {
            if (PlanEditorWindow.For(this) is { } window)
                window.UpdateStatusBar();
        }

        private static string FormatTime(TimeSpan time)
            => TimeFormatHelper.Format(time, DurationStyle.Full, Loc.Get("PlanEditor.Done"));

        private static string RomanNumeral(int level) => level switch
        {
            1 => "I",
            2 => "II",
            3 => "III",
            4 => "IV",
            5 => "V",
            _ => level.ToString()
        };

        #endregion

        #region Segment Info

        private sealed class SegmentInfo
        {
            public int Index { get; init; }
            public string FocusLabel { get; init; } = "";
            public string PrimaryShort { get; init; } = "";
            public string SecondaryShort { get; init; } = "";
            public int SkillCount { get; init; }
            public TimeSpan TrainingTime { get; init; }
            public double AvgSpPerHour { get; init; }
            public EveAttribute DominantPrimary { get; init; }
            public EveAttribute DominantSecondary { get; init; }
            public PlanEntry? RemapEntry { get; init; }
        }

        #endregion
    }
}
