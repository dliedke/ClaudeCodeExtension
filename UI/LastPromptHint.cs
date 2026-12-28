/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: "Keep last prompt visible" hint text, shared by the panel prompt box and the chat composer
 *
 * *******************************************************************************************************************/

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using static ClaudeCodeVS.UI.Loc;

namespace ClaudeCodeVS.UI
{
    /// <summary>Fills the dimmed text laid over an empty prompt box with the last prompt sent (issue #201).</summary>
    public static class LastPromptHint
    {
        public static void Show(TextBlock target, string prompt)
        {
            // Text first: it also drops a {local:Loc} binding the XAML may have put on the property.
            target.Text = string.Empty;
            target.Inlines.Clear();
            target.Inlines.Add(new Run(L("Last prompt sent (Ctrl+Up to edit and resend):")) { FontStyle = FontStyles.Italic });
            target.Inlines.Add(new LineBreak());
            target.Inlines.Add(new Run(prompt));
        }
    }
}
