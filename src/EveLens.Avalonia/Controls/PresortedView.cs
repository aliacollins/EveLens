// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia.Collections;
using Avalonia.Controls;

namespace EveLens.Avalonia.Controls
{
    /// <summary>
    /// Wraps items a ViewModel has already sorted, so a DataGrid shows the sort arrow
    /// on the right column header without sorting the items again.
    /// </summary>
    internal static class PresortedView
    {
        /// <param name="items">The items, in display order.</param>
        /// <param name="sortColumn">The column they are sorted by, or null when it is not shown.
        /// Needs a SortMemberPath, which is how the grid finds the header.</param>
        /// <param name="ascending">The sort direction.</param>
        public static DataGridCollectionView Create(IList items, DataGridColumn? sortColumn, bool ascending)
        {
            var view = new DataGridCollectionView(items);
            if (!string.IsNullOrEmpty(sortColumn?.SortMemberPath))
                view.SortDescriptions.Add(new KeepOrderSortDescription(sortColumn.SortMemberPath, ascending));
            return view;
        }

        /// <summary>
        /// Names a column and direction but treats all items as equal. The grid's sort is
        /// stable, so the order stays as given.
        /// </summary>
        private sealed class KeepOrderSortDescription : DataGridSortDescription
        {
            public KeepOrderSortDescription(string propertyPath, bool ascending)
            {
                PropertyPath = propertyPath;
                Direction = ascending ? ListSortDirection.Ascending : ListSortDirection.Descending;
            }

            public override string PropertyPath { get; }

            public override ListSortDirection Direction { get; }

            public override IComparer<object> Comparer { get; } =
                Comparer<object>.Create((_, _) => 0);
        }
    }
}
