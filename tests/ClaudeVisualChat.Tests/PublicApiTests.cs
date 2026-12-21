using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;
using ClaudeCliProtocol;

namespace ClaudeVisualChat.Tests;

/// <summary>Names of the public API, fixed before the first release: renaming later breaks the apps that use it.</summary>
public class PublicApiTests
{
    /// <summary>The values of ToolStatus in 0.13.0 stay as they were, and Stopped comes last: a host may store the numbers.</summary>
    [Fact]
    public void ToolStatus_keeps_its_0_13_0_values_and_Stopped_comes_last()
    {
        Assert.Equal(0, (int)ToolStatus.Running);
        Assert.Equal(1, (int)ToolStatus.Succeeded);
        Assert.Equal(2, (int)ToolStatus.Failed);
        Assert.Equal(3, (int)ToolStatus.Rejected);
        Assert.Equal(4, (int)ToolStatus.Stopped);
        Assert.Equal(ToolStatus.Stopped, Enum.GetValues(typeof(ToolStatus)).Cast<ToolStatus>().Max());
        Assert.Equal(5, Enum.GetValues(typeof(ToolStatus)).Length);
    }

    private static readonly Assembly Library = typeof(ChatConversation).Assembly;

    /// <summary>The ClaudeCliProtocol package, which holds the events, the content blocks, the readers and the catalog types since 0.12.0.</summary>
    private static readonly Assembly ProtocolLibrary = typeof(ClaudeCliProtocol.ClaudeEvent).Assembly;

    /// <summary>The public types a host sees: the ones of this library and the ones of the protocol package it brings.</summary>
    private static System.Type[] PublicTypes() => Library.GetExportedTypes().Concat(ProtocolLibrary.GetExportedTypes()).ToArray();

    /// <summary>
    /// The names of the public types of every Avalonia assembly an app gets with the library: the ones beside the tests,
    /// but for the headless ones, which only the tests use.
    /// </summary>
    private static HashSet<string> AvaloniaTypeNames()
    {
        var files = Directory.GetFiles(AppContext.BaseDirectory, "Avalonia*.dll")
            .Where(f => !Path.GetFileName(f).StartsWith("Avalonia.Headless", StringComparison.Ordinal))
            .ToArray();
        var read = files.Select(f => Path.GetFileNameWithoutExtension(f)).ToList();
        Assert.Contains("Avalonia.Base", read);
        Assert.Contains("Avalonia.Controls", read);
        Assert.Contains("Avalonia.Markup.Xaml", read);
        Assert.Contains("Avalonia.Skia", read);
        // CompiledAvaloniaXaml holds what the XAML compiler writes into every assembly that has XAML (!XamlLoader,
        // !AvaloniaResources), this library included: names no source file can spell
        return files.SelectMany(f => Assembly.LoadFrom(f).GetExportedTypes())
            .Where(t => t.Namespace != "CompiledAvaloniaXaml")
            .Select(t => t.Name)
            .ToHashSet();
    }

    [Fact]
    public void No_public_type_shares_its_name_with_an_avalonia_type()
    {
        var avalonia = AvaloniaTypeNames();
        var clashes = Library.GetExportedTypes().Where(t => avalonia.Contains(t.Name)).Select(t => t.FullName).ToList();
        Assert.Empty(clashes);
    }

    [Fact]
    public void The_protocol_namespace_keeps_only_StdinMessages()
    {
        // the rest of ClaudeVisualChat.Protocol is ClaudeCliProtocol now (0.12.0)
        Assert.Equal(new[] { "StdinMessages" },
            Library.GetExportedTypes().Where(t => t.Namespace == "ClaudeVisualChat.Protocol").Select(t => t.Name).ToArray());
        Assert.Null(Library.GetType("ClaudeVisualChat.Protocol.StreamJsonParser"));
        Assert.Null(Library.GetType("ClaudeVisualChat.SlashCommand"));
        Assert.Null(Library.GetType("ClaudeVisualChat.ChatCommand"));
    }

    [Fact]
    public void No_public_type_shares_its_name_with_a_protocol_type()
    {
        // a host imports both namespaces: a name in both would be ambiguous in every file that uses it
        var protocol = ProtocolLibrary.GetExportedTypes().Where(t => !t.IsNested).Select(t => t.Name).ToHashSet();
        Assert.Empty(Library.GetExportedTypes().Where(t => !t.IsNested && protocol.Contains(t.Name)).Select(t => t.FullName));
    }

    [Fact]
    public void No_protocol_type_shares_its_name_with_an_avalonia_type()
    {
        // the same, for the files of a host that import Avalonia and the protocol package
        var avalonia = AvaloniaTypeNames();
        Assert.Empty(ProtocolLibrary.GetExportedTypes().Where(t => !t.IsNested && avalonia.Contains(t.Name)).Select(t => t.FullName));
    }

    [Fact]
    public void The_library_depends_on_the_protocol_package()
    {
        Assert.Contains("ClaudeCliProtocol", Library.GetReferencedAssemblies().Select(a => a.Name));
        // the conversation takes the package's events, not copies of them
        Assert.Same(ProtocolLibrary, typeof(ChatConversation).GetMethod("Apply")!.GetParameters().Single().ParameterType.Assembly);
        Assert.Same(ProtocolLibrary, typeof(PermissionAnsweredEventArgs).GetProperty("Decision")!.PropertyType.Assembly);
        // and gives its commands
        Assert.Equal(typeof(ClaudeCliProtocol.SendUserMessage), typeof(MessageSubmittedEventArgs).GetMethod("ToCommand")?.ReturnType);
        Assert.Equal(typeof(ClaudeCliProtocol.AnswerPermission), typeof(PermissionAnsweredEventArgs).GetMethod("ToCommand")?.ReturnType);
    }

    [Fact]
    public void Public_names_are_the_ones_of_the_first_release()
    {
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();

        Assert.Contains("ClaudeCliProtocol.TextContentBlock", names);
        Assert.DoesNotContain("ClaudeCliProtocol.TextBlock", names); // Avalonia.Controls.TextBlock
        Assert.Contains("ClaudeVisualChat.ChatObservableObject", names);
        Assert.DoesNotContain("ClaudeVisualChat.ObservableObject", names); // CommunityToolkit.Mvvm's
        Assert.DoesNotContain("ClaudeVisualChat.Controls.ToolCallView", names); // drawn by the view, like the reply box
        Assert.DoesNotContain("ClaudeVisualChat.Controls.ChatComposer", names);
        Assert.DoesNotContain("ClaudeVisualChat.Controls.PermissionPrompt", names);
        Assert.Contains("ClaudeVisualChat.PermissionModeRequestedEventArgs", names);
        Assert.Contains("ClaudeVisualChat.ModelRequestedEventArgs", names);
        Assert.DoesNotContain("ClaudeVisualChat.PermissionModeChangedEventArgs", names);
        Assert.DoesNotContain("ClaudeVisualChat.ModelChangedEventArgs", names);
    }

    [Fact]
    public void The_conversation_tells_what_the_user_asks_for()
    {
        // raised on the user's request, before the claude confirms: "Requested", not "Changed"
        var events = typeof(ChatConversation).GetEvents().Select(e => e.Name).ToList();
        Assert.Contains("PermissionModeRequested", events);
        Assert.Contains("ModelRequested", events);
        Assert.DoesNotContain("PermissionModeChanged", events);
        Assert.DoesNotContain("ModelChanged", events);
    }

    [Fact]
    public void The_conversation_can_take_a_message_back()
    {
        var undo = typeof(ChatConversation).GetMethod("UndoSubmit");
        Assert.NotNull(undo);
        Assert.Equal(typeof(bool), undo!.ReturnType);
        Assert.Equal(typeof(MessageSubmittedEventArgs), Assert.Single(undo.GetParameters()).ParameterType);
        Assert.Equal(typeof(System.EventHandler<MessageSubmittedEventArgs>),
            typeof(ChatConversation).GetEvent("SubmitUndone")?.EventHandlerType);
    }

    [Fact]
    public void The_view_has_a_read_only_mode()
    {
        var view = typeof(ClaudeVisualChat.Controls.ClaudeChatView);
        var property = view.GetProperty("IsReadOnly");
        Assert.NotNull(property);
        Assert.Equal(typeof(bool), property!.PropertyType);
        Assert.NotNull(view.GetField("IsReadOnlyProperty"));
    }

    [Fact]
    public void The_touch_api_exists()
    {
        // the touch layout (0.5.0)
        var layout = PublicTypes().SingleOrDefault(t => t.FullName == "ClaudeVisualChat.ChatLayout");
        Assert.NotNull(layout);
        Assert.True(layout!.IsEnum);
        Assert.Equal(new[] { "Desktop", "Touch" }, System.Enum.GetNames(layout));
        var view = typeof(ClaudeVisualChat.Controls.ClaudeChatView);
        Assert.Equal(layout, view.GetProperty("Layout")?.PropertyType);
        Assert.NotNull(view.GetField("LayoutProperty"));

        // what the host puts in the usage sheet, under the context window; the sheet's texts
        Assert.Equal(typeof(object), view.GetProperty("UsageSheetContent")?.PropertyType);
        Assert.NotNull(view.GetField("UsageSheetContentProperty"));
        foreach (var text in new[] { "ContextSection", "ContextWindow", "PercentUsed", "TokensOfWindow", "PlanUsage", "Refresh" })
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);

        // the reply box's field name, and the notice of the invisible characters taken out of the text (0.6.0)
        foreach (var text in new[]
        {
            "MessageInput", "InvisibleRemovedOne", "InvisibleRemoved", "InvisibleReview", "InvisibleReviewCtrl", "InvisibleEmpty",
            "InvisiblePasted", "DismissNotice",
            // the 50,000-character limit of the reply box (0.8.0)
            "InvisibleTooLong", "PromptOverLimitOne", "PromptOverLimit", "PasteOverLimitOne", "PasteOverLimit",
            // the command palette's groups and rows (Task 32)
            "PaletteContext", "PaletteCustomize", "PaletteSettings", "PaletteSupport", "PaletteAttachFile", "PaletteSwitchModel",
            "PaletteAccountUsage", "PaletteHelpDocs",
            // the drop overlay (Task 33)
            "DropToAttach", "UnsupportedFileTypes",
        })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }

        // the palette's rows are the component's own: the action the other tasks add rows with is not public
        Assert.False(Library.GetType("ClaudeVisualChat.Controls.PaletteAction")!.IsPublic);
        Assert.False(Library.GetType("ClaudeVisualChat.Controls.CommandPalette")!.IsPublic);

        // the host's back button, which does not arrive as Esc on Android: it closes what is on top and says whether it did
        var close = view.GetMethod("CloseTopLayer");
        Assert.NotNull(close);
        Assert.Equal(typeof(bool), close!.ReturnType);
        Assert.Empty(close.GetParameters());

        // a host that dims its own parts with the sheets: whether one is open (read only, for a binding), and the tap on its veil
        Assert.Equal(typeof(bool), view.GetProperty("IsSheetOpen")?.PropertyType);
        Assert.Null(view.GetProperty("IsSheetOpen")!.GetSetMethod());
        Assert.Equal(typeof(Avalonia.DirectProperty<ClaudeVisualChat.Controls.ClaudeChatView, bool>), view.GetField("IsSheetOpenProperty")?.FieldType);
        var dismiss = view.GetMethod("DismissSheet");
        Assert.NotNull(dismiss);
        Assert.Equal(typeof(bool), dismiss!.ReturnType);
        Assert.Empty(dismiss.GetParameters());
        foreach (var text in new[] { "AgentMapSubtitleTouch", "AgentMapSubtitleTouchOne" })
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);

        // the speech to text a host offers to the reply box: the touch layout shows a microphone while it is available
        var dictation = PublicTypes().SingleOrDefault(t => t.FullName == "ClaudeVisualChat.IChatDictation");
        Assert.NotNull(dictation);
        Assert.True(dictation!.IsInterface);
        Assert.Equal(typeof(bool), dictation.GetProperty("IsAvailable")?.PropertyType);
        Assert.Equal(typeof(System.EventHandler), dictation.GetEvent("AvailabilityChanged")?.EventHandlerType);
        var listen = dictation.GetMethod("ListenAsync");
        Assert.NotNull(listen);
        Assert.Equal(typeof(System.Threading.Tasks.Task<string>), listen!.ReturnType);
        Assert.Equal(new[] { typeof(System.IProgress<string>), typeof(System.Threading.CancellationToken) }, listen.GetParameters().Select(p => p.ParameterType));
        Assert.Equal(dictation, view.GetProperty("Dictation")?.PropertyType);
        Assert.NotNull(view.GetField("DictationProperty"));
        foreach (var text in new[] { "Dictate", "StopDictation" })
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
    }

    [Fact]
    public void The_permission_card_api_exists()
    {
        // the card of the extension 2.1.310 (0.6.0): the request's agent, "No" first, and no rule to remember
        foreach (var type in new[] { typeof(PendingPermission), typeof(ClaudeCliProtocol.PermissionRequested) })
        {
            Assert.Equal(typeof(string), type.GetProperty("AgentId")?.PropertyType);
            Assert.Equal(typeof(bool), type.GetProperty("DefaultToNo")?.PropertyType);
            Assert.Equal(typeof(bool), type.GetProperty("SuppressAlwaysAllowRule")?.PropertyType);
        }
        // why the claude asks and what a hook said (0.10.0): the raw fields on both, and on the request the texts the card shows
        foreach (var type in new[] { typeof(PendingPermission), typeof(ClaudeCliProtocol.PermissionRequested) })
        {
            foreach (var name in new[] { "DecisionReason", "DecisionReasonType", "DecisionReasonCode", "McpServerSource" })
                Assert.Equal(typeof(string), type.GetProperty(name)?.PropertyType);
        }
        foreach (var name in new[] { "AskReason", "HookReason" })
        {
            var property = typeof(PendingPermission).GetProperty(name);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Null(property!.SetMethod);                                    // worked out from the raw fields
        }
        foreach (var text in new[] { "PermissionHookSays", "PermissionWhyAsks", "PermissionRequestDetails" })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
        // the positional constructor does not change
        Assert.Equal(8, Assert.Single(typeof(PendingPermission).GetConstructors()).GetParameters().Length);
        foreach (var text in new[]
        {
            "PermissionBash", "PermissionPowerShell", "PermissionEdit", "PermissionWrite", "PermissionRead", "PermissionGlob",
            "PermissionGlobAnywhere", "PermissionGrep", "PermissionGrepAnywhere", "PermissionWebFetch", "PermissionWebSearch",
            "PermissionAllowedDomains", "PermissionBlockedDomains", "PermissionSkill", "PermissionSkillNote", "PermissionSkillArguments",
            "PermissionProceed", "PermissionDetails", "PermissionRefuse", "PermissionEscToCancel", "WaitingForPermission",
            "PermissionCollapse", "PermissionExpand",
            // option 2 names the rule and where it is saved
            "AllowAlwaysOneRule", "AllowAlwaysTwoRules", "AllowAlwaysManyRules", "AllowAlwaysMoreRules", "AllowAlwaysOneDirectory",
            "AllowAlwaysManyDirectories", "AllowAlwaysAllEdits", "AllowAlwaysNormalMode", "AllowAlwaysThisProjectJustYou",
            "AllowAlwaysThisProjectJustYouTip", "AllowAlwaysAllProjects", "AllowAlwaysAllProjectsTip", "AllowAlwaysThisProjectShared",
            "AllowAlwaysThisProjectSharedTip", "AllowAlwaysThisSession", "AllowAlwaysThisSessionTip",
        })
        {
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        }
        // and the mode change that comes with the rules or the folders, after where they are saved
        foreach (var text in new[] { "AllowAlwaysAndAllEdits", "AllowAlwaysAndNormalMode", "AllowAlwaysAndMode" })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
    }

    [Fact]
    public void The_plan_card_api_exists()
    {
        // the plan card (0.6.0): its texts; the plan under review and how it ended stay internal
        foreach (var text in new[]
        {
            "PlanAccept", "PlanCommentHint", "PlanYesAutoMode", "PlanYesAutoAccept", "PlanYesManual", "PlanKeepPlanning",
        })
        {
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        }
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.DoesNotContain("ClaudeVisualChat.PlanReview", names);
        Assert.DoesNotContain("ClaudeVisualChat.PlanOutcome", names);
        Assert.Null(typeof(ChatConversation).GetMethod("ApprovePlan"));
    }

    [Fact]
    public void The_plan_document_api_exists()
    {
        // the plan's document over the list and its row in the timeline (0.6.0): their texts; the panel itself stays internal
        foreach (var text in new[]
        {
            "PlanTitle", "PlanModeTool", "PlanApproved", "PlanStayedInPlanMode", "PlanReadyForReview", "PlanSelectToComment",
        })
        {
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        }
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.DoesNotContain("ClaudeVisualChat.Controls.PlanDocumentPanel", names);
        Assert.Null(typeof(ClaudeVisualChat.Controls.ClaudeChatView).GetMethod("ShowPlan"));
    }

    [Fact]
    public void The_tool_model_api_exists()
    {
        // the whole result, the typed reason of a refusal and the two interruption lines (0.6.0)
        Assert.Equal(typeof(string), typeof(ToolCallItem).GetProperty("FullResultText")?.PropertyType);
        Assert.Equal(typeof(string), typeof(ToolCallItem).GetProperty("RejectionReason")?.PropertyType);
        Assert.NotNull(typeof(ToolCallItem).GetProperty("ResultText")); // the short form stays
        Assert.NotNull(typeof(ToolCallItem).GetProperty("HiddenResultLines"));
        // the open or cut state of a tool's output and command (0.6.0): in the item, because the list recycles its rows
        foreach (var name in new[] { "IsOutputExpanded", "IsInputExpanded" })
        {
            var open = typeof(ToolCallItem).GetProperty(name);
            Assert.Equal(typeof(bool), open?.PropertyType);
            Assert.True(open!.CanWrite && open.SetMethod!.IsPublic);
        }
        // Edit and Write of 2.1.310 and the Diff View (0.6.0)
        foreach (var text in new[] { "ToolReason", "ToolShowFullText", "ToolCutText", "WriteSucceeded", "ClickToExpand", "TapToExpand", "DiffViewTitle", "CopyCode", "CopyCodeToClipboard" })
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        // Glob, Grep and the web tools of 2.1.310 (0.6.0)
        foreach (var text in new[] { "GlobNone", "GlobOne", "GlobMany", "GrepNone", "GrepOne", "GrepMany", "FetchedFrom", "WebAllowed", "WebBlocked" })
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        // the names of the tools the rows write (0.6.0): the same in every language
        foreach (var text in new[] { "AgentToolTitle", "WebFetchToolTitle", "WebSearchToolTitle", "ChromeToolTitle" })
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        // the Artifact line and the notebook edit of 2.1.310 (0.6.0)
        foreach (var text in new[] { "ArtifactToolTitle", "ArtifactCreated", "ArtifactOpened", "ArtifactPublished", "ArtifactOpenLink", "NotebookEditTitle", "NotebookPending", "NotebookSuccess", "NotebookFailed", "NotebookNoContent" })
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        // MCP and Claude in Chrome rows of 2.1.310 (0.6.0): the images a result carried, and the lines the Chrome actions leave
        var images = typeof(ToolCallItem).GetProperty("ResultImages");
        Assert.Equal(typeof(System.Collections.Generic.IReadOnlyList<ChatImage>), images?.PropertyType);
        Assert.False(images!.SetMethod!.IsPublic); // the conversation sets it
        var blockImages = typeof(ClaudeCliProtocol.ToolResultBlock).GetProperty("Images");
        Assert.Equal(typeof(System.Collections.Generic.IReadOnlyList<ClaudeCliProtocol.ImageBlock>), blockImages?.PropertyType);
        Assert.Contains(blockImages!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        foreach (var text in new[]
        {
            "ChromeActionCompleted", "ChromeScreenshot", "ChromeNavigated", "ChromeTabCreated", "ChromeTabsRead", "ChromeInputCompleted",
            "ChromeWindowResized", "ChromeSearchCompleted", "ChromeGifCompleted", "ChromeConsoleRetrieved", "ChromeNetworkRetrieved",
            "ChromeScriptExecuted", "ChromePageRead", "ChromeTextRetrieved", "ChromeImageUploaded", "ChromePlanUpdated",
        })
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        var max = typeof(ToolPresentation).GetField("MaxKeptResultChars");
        Assert.Equal(500_000, max!.GetRawConstantValue());
        Assert.Contains("ToolInterrupted", System.Enum.GetNames(typeof(NoticeKind)));
        Assert.Equal(new[] { "Interrupted", "Compacted", "ApiRetry", "TurnFailed", "ToolInterrupted" }, System.Enum.GetNames(typeof(NoticeKind)));
        Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty("ToolInterrupted")?.PropertyType);
        Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty("ToolRejected")?.PropertyType); // public, so it stays
        var ansi = typeof(ClaudeCliProtocol.AnsiText);
        Assert.True(ansi.IsAbstract && ansi.IsSealed && ansi.IsPublic);
        Assert.Equal(typeof(string), ansi.GetMethod("Strip", new[] { typeof(string) })?.ReturnType);
    }

    [Fact]
    public void The_agent_row_api_exists()
    {
        // the Agent row of 2.1.310 (0.6.0): the prompt, the wait for a permission, and the background line's texts; what the agents it
        // started are doing stays internal
        var agentPrompt = typeof(AgentInfo).GetProperty("Prompt");
        Assert.Equal(typeof(string), agentPrompt?.PropertyType);
        Assert.False(agentPrompt!.SetMethod!.IsPublic); // the conversation sets it
        var waiting = typeof(AgentInfo).GetProperty("IsWaitingForPermission");
        Assert.Equal(typeof(bool), waiting?.PropertyType);
        Assert.False(waiting!.SetMethod!.IsPublic); // the conversation sets it
        var prompt = typeof(ClaudeCliProtocol.AgentTaskStarted).GetProperty("Prompt");
        Assert.Equal(typeof(string), prompt?.PropertyType);
        Assert.Contains(prompt!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        Assert.Equal(7, typeof(ClaudeCliProtocol.AgentTaskStarted).GetConstructors().Single().GetParameters().Length); // no new positional parameter
        Assert.Null(typeof(AgentInfo).GetProperty("Nested"));
        foreach (var text in new[]
        {
            "AgentWorkingInBackground", "AgentWorkingInBackgroundOn", "AgentWaitingForPermission", "AgentWaitingAlongWithNested",
            "AgentFailedWith", "AgentNestedWaiting", "AgentNestedWorking", "AgentNestedFailed", "AgentNestedStopped", "AgentTasksHint",
        })
        {
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        }
    }

    [Fact]
    public void The_long_prompt_api_exists()
    {
        // a long prompt folded behind "Show more" (0.6.0): the open state in the item, because the list recycles its rows
        var open = typeof(UserMessageItem).GetProperty("IsTextExpanded");
        Assert.Equal(typeof(bool), open?.PropertyType);
        Assert.True(open!.CanWrite && open.SetMethod!.IsPublic);
        Assert.True(typeof(System.ComponentModel.INotifyPropertyChanged).IsAssignableFrom(typeof(UserMessageItem)));
        foreach (var text in new[] { "ShowMore", "ShowLess" })
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        // the fold and the prompt pinned at the top stay internal
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.DoesNotContain("ClaudeVisualChat.Controls.FoldedText", names);
        Assert.DoesNotContain("ClaudeVisualChat.Controls.StickyPrompt", names);
    }

    [Fact]
    public void The_scroll_on_send_and_timestamps_api_exists()
    {
        // the extension's scrollToBottomOnSend and showMessageTimestamps (0.6.0): two properties of the view, both on by default
        var view = typeof(ClaudeVisualChat.Controls.ClaudeChatView);
        foreach (var name in new[] { "ScrollToEndOnSend", "ShowTimestamps" })
        {
            var property = view.GetProperty(name);
            Assert.Equal(typeof(bool), property?.PropertyType);
            Assert.True(property!.SetMethod!.IsPublic);
            var field = view.GetField(name + "Property");
            Assert.Equal(typeof(Avalonia.StyledProperty<bool>), field?.FieldType);
            Assert.True(((Avalonia.StyledProperty<bool>)field!.GetValue(null)!).GetDefaultValue(view));
        }
        // the date line's texts; the line itself stays internal
        foreach (var text in new[] { "MonthNames", "DateFormat", "DateWithYearFormat" })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.DoesNotContain("ClaudeVisualChat.Controls.DateSeparator", names);
    }

    [Fact]
    public void The_auto_mode_and_model_fallback_strings_and_the_view_property_fields_exist()
    {
        // the auto mode notice and the model fallback band (0.6.0): texts, init only
        foreach (var text in new[]
                 {
                     "AutoModeEnabled", "AutoModeNoticeBody", "LearnMore", "ModelFallbackWhy", "ModelFallbackHide", "ModelFallbackWhyBody",
                 })
        {
            var strings = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), strings?.PropertyType);
            Assert.Contains(strings!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
        }
        // the two styled property fields of the view, by their names
        var view = typeof(ClaudeVisualChat.Controls.ClaudeChatView);
        Assert.Equal(typeof(Avalonia.StyledProperty<bool>), view.GetField("ScrollToEndOnSendProperty")?.FieldType);
        Assert.Equal(typeof(Avalonia.StyledProperty<bool>), view.GetField("ShowTimestampsProperty")?.FieldType);
    }

    [Fact]
    public void The_focus_view_api_exists()
    {
        // the extension's claudeCode.focusView (0.6.0): a property of the view, off by default
        var view = typeof(ClaudeVisualChat.Controls.ClaudeChatView);
        var property = view.GetProperty("FocusView");
        Assert.Equal(typeof(bool), property?.PropertyType);
        Assert.True(property!.SetMethod!.IsPublic);
        var field = view.GetField("FocusViewProperty");
        Assert.Equal(typeof(Avalonia.StyledProperty<bool>), field?.FieldType);
        Assert.False(((Avalonia.StyledProperty<bool>)field!.GetValue(null)!).GetDefaultValue(view));
        // its texts, init only
        foreach (var text in new[]
                 {
                     "PaletteFocusView", "PaletteFocusViewTip", "FocusToolCalls", "FocusToolCallsOne", "FocusFailed", "FocusHiddenSteps",
                     "FocusHiddenStepsOne", "FocusThinkingNow", "FocusRunning", "FocusWaitingForPermission", "FocusWaitingForAnswer",
                     "FocusCollapse", "FocusMoreAgents", "FocusAgentTools", "FocusAgentToolsOne", "FocusAgentsCombined",
                 })
        {
            var strings = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), strings?.PropertyType);
            Assert.Contains(strings!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
        }
        // the projection and its fold stay the library's own
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.DoesNotContain("ClaudeVisualChat.Controls.FocusProjection", names);
        Assert.DoesNotContain("ClaudeVisualChat.Controls.FocusFoldItem", names);
    }

    [Fact]
    public void The_response_actions_api_exists()
    {
        // the actions under a reply (0.6.0): the bookmark and the line's uuid on the reply, a link event for the host and the rating
        var bookmarked = typeof(AssistantTextItem).GetProperty("IsBookmarked");
        Assert.Equal(typeof(bool), bookmarked?.PropertyType);
        Assert.True(bookmarked!.SetMethod!.IsPublic);
        var uuid = typeof(AssistantTextItem).GetProperty("Uuid");
        Assert.Equal(typeof(string), uuid?.PropertyType);
        Assert.False(uuid!.SetMethod!.IsPublic); // the conversation sets it
        Assert.Null(typeof(AssistantTextItem).GetProperty("Rating")); // the rating shown stays internal
        var blockUuid = typeof(ClaudeCliProtocol.AssistantBlock).GetProperty("Uuid");
        Assert.Equal(typeof(string), blockUuid?.PropertyType);
        Assert.Contains(blockUuid!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        Assert.Equal(3, typeof(ClaudeCliProtocol.AssistantBlock).GetConstructors().Single().GetParameters().Length); // no new positional parameter

        var conversation = typeof(ChatConversation);
        Assert.Equal(typeof(System.EventHandler<LinkRequestedEventArgs>), conversation.GetEvent("LinkRequested")?.EventHandlerType);
        Assert.Equal(typeof(System.EventHandler<FeedbackRequestedEventArgs>), conversation.GetEvent("FeedbackRequested")?.EventHandlerType);
        Assert.Equal(typeof(System.EventHandler<PathActivatedEventArgs>), conversation.GetEvent("PathActivated")?.EventHandlerType);
        Assert.Equal(typeof(string), typeof(PathActivatedEventArgs).GetProperty("Path")?.PropertyType);
        Assert.Equal(typeof(int?), typeof(PathActivatedEventArgs).GetProperty("Line")?.PropertyType);
        Assert.NotNull(typeof(PathActivatedEventArgs).GetConstructor(new[] { typeof(string), typeof(int?) }));
        Assert.True(typeof(PathActivatedEventArgs).IsSealed);
        Assert.Equal(typeof(string), typeof(LinkRequestedEventArgs).GetProperty("Url")?.PropertyType);
        Assert.NotNull(typeof(LinkRequestedEventArgs).GetConstructor(new[] { typeof(string) }));
        Assert.Equal(typeof(AssistantTextItem), typeof(FeedbackRequestedEventArgs).GetProperty("Item")?.PropertyType);
        Assert.Equal(typeof(bool?), typeof(FeedbackRequestedEventArgs).GetProperty("Positive")?.PropertyType);
        Assert.Equal(typeof(string), typeof(FeedbackRequestedEventArgs).GetProperty("Details")?.PropertyType);
        Assert.NotNull(typeof(FeedbackRequestedEventArgs).GetConstructor(new[] { typeof(AssistantTextItem), typeof(bool?), typeof(string) }));
        // what the conversation does with them stays internal (the bookmarks list is public, for the bookmarks panel: its own test)
        foreach (var member in new[] { "ToggleBookmark", "RequestLink", "CanOpenLinks", "CanActivatePaths", "ActivatePath", "CanSendFeedback", "RateAnswer" })
            Assert.Empty(conversation.GetMember(member));
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.DoesNotContain("ClaudeVisualChat.Controls.ResponseActions", names);
        Assert.DoesNotContain("ClaudeVisualChat.Controls.FeedbackDialog", names);
        foreach (var text in new[]
        {
            "CopyResponse", "CopyResponseToClipboard", "BookmarkResponse", "RemoveBookmark", "GoodResponse", "BadResponse",
            "FeedbackLearnHow", "FeedbackThanks", "FeedbackLearnHowShort", "FeedbackTitle", "FeedbackPlaceholder", "FeedbackSkip",
            "FeedbackSend",
        })
        {
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        }
    }

    [Fact]
    public void The_plan_comment_api_exists()
    {
        // the comments on the plan (0.6.0): their texts; the controls and the comment itself stay internal
        foreach (var text in new[]
        {
            "PlanAddComment", "PlanCommentPlaceholder", "PlanCommentCancel", "PlanComments", "PlanRemoveComment",
            "PlanContinuePlanning", "PlanOneCommentIncluded", "PlanCommentsIncluded", "PlanSendFeedback",
        })
        {
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        }
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.DoesNotContain("ClaudeVisualChat.PlanComment", names);
        Assert.DoesNotContain("ClaudeVisualChat.Controls.PlanCommentBox", names);
        Assert.DoesNotContain("ClaudeVisualChat.Controls.PlanTextBlock", names);
        Assert.DoesNotContain("ClaudeVisualChat.Controls.PlanCommentRequest", names);
    }

    [Fact]
    public void The_dictation_interface_is_documented()
    {
        // the XML documentation travels in the package, beside the dll: a member without a summary shows nothing in the host's IntelliSense
        var xml = System.IO.Path.ChangeExtension(Library.Location, ".xml");
        Assert.True(System.IO.File.Exists(xml), xml);
        var summarized = System.Xml.Linq.XDocument.Load(xml).Descendants("member")
            .Where(m => !string.IsNullOrWhiteSpace((string?)m.Element("summary")))
            .Select(m => (string)m.Attribute("name")!)
            .ToHashSet();
        foreach (var member in new[]
        {
            "T:ClaudeVisualChat.IChatDictation",
            "P:ClaudeVisualChat.IChatDictation.IsAvailable",
            "E:ClaudeVisualChat.IChatDictation.AvailabilityChanged",
            "M:ClaudeVisualChat.IChatDictation.ListenAsync(System.IProgress{System.String},System.Threading.CancellationToken)",
        })
        {
            Assert.True(summarized.Contains(member), member + " has no summary");
        }
    }

    [Fact]
    public void The_bar_api_exists()
    {
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        foreach (var type in new[]
        {
            "ClaudeVisualChat.ChatImage", "ClaudeVisualChat.AddImageResult", "ClaudeCliProtocol.SlashCommand",
            "ClaudeCliProtocol.ModelOption", "ClaudeCliProtocol.ContextUsage", "ClaudeCliProtocol.ContextCategory",
            "ClaudeCliProtocol.UsageLimits", "ClaudeCliProtocol.UsageWindow", "ClaudeVisualChat.ChatPanel",
            "ClaudeVisualChat.ChatBrowserStatus", "ClaudeVisualChat.ChatRemoteControlStatus",
            "ClaudeVisualChat.EffortRequestedEventArgs", "ClaudeVisualChat.CommandInvokedEventArgs",
            "ClaudeVisualChat.RemoteControlLinkRequestedEventArgs", "ClaudeVisualChat.CommandOutputItem",
            "ClaudeCliProtocol.SettingsApplied", "ClaudeCliProtocol.ModelRefusalFallback",
        })
        {
            Assert.Contains(type, names);
        }

        var conversation = typeof(ChatConversation);
        foreach (var member in new[]
        {
            "Attachments", "MaxImages", "ImageBudgetBytes", "MaxImageSide", "AvailableModels", "CurrentModel", "ModelSuffix", "Effort",
            "RequestedEffort", "Commands", "TerminalCommands", "PaletteCommands", "ShownPanel", "ContextUsage",
            "UsageLimits", "Clock", "PromptCacheExpiresAt", "PromptCacheTtl", "IsPromptCacheCompacted", "BrowserStatus",
            "BrowserError", "RemoteControlStatus", "RemoteControlUrl", "RemoteControlError",
            "AddImageAsync", "RemoveAttachment", "SetEffort", "InvokeCommand", "DisconnectBrowser", "OpenRemoteControl",
            "ClosePanel", "EffortRequested", "CommandInvoked", "BrowserDisconnectRequested", "RemoteControlLinkRequested",
            "AutoModeNoticeSeen", "LastModelFallback", "DismissModelFallback", "FastModeState",
        })
        {
            Assert.True(conversation.GetMember(member).Length > 0, "ChatConversation." + member);
        }
        // the fast mode bolt (0.6.0): the state is read-only on the conversation, and the two events carry it as an init property
        Assert.Null(conversation.GetProperty("FastModeState")!.SetMethod?.IsPublic == true ? "public setter" : null);
        foreach (var type in new[] { typeof(ClaudeCliProtocol.SessionStarted), typeof(ClaudeCliProtocol.TurnCompleted) })
            Assert.Equal(typeof(string), type.GetProperty("FastModeState")!.PropertyType);
        foreach (var text in new[] { "NetworkAccessToolTitle", "PermissionNetworkAccess", "FastModeEnabled", "FastModeCoolingDown" })
            Assert.NotNull(typeof(ChatStrings).GetProperty(text));

        // the agent map (0.4.0)
        foreach (var type in new[]
        {
            "ClaudeVisualChat.AgentInfo", "ClaudeVisualChat.AgentStatus",
            "ClaudeCliProtocol.AgentTaskStarted", "ClaudeCliProtocol.AgentTaskProgress",
            "ClaudeCliProtocol.AgentTaskUpdated", "ClaudeCliProtocol.AgentTaskFinished",
        })
        {
            Assert.Contains(type, names);
        }
        Assert.DoesNotContain("ClaudeCliProtocol.TaskNotificationText", names);
        Assert.DoesNotContain("ClaudeVisualChat.TaskNotificationText", names); // this library's own copy of it, and JsonHelpers too
        Assert.DoesNotContain("ClaudeVisualChat.JsonHelpers", names);
        foreach (var member in new[] { "Agents", "RunningAgents", "ShowAgents" })
            Assert.True(conversation.GetMember(member).Length > 0, "ChatConversation." + member);
        Assert.True(System.Enum.IsDefined(typeof(ChatPanel), "Agents"));
        foreach (var member in new[]
        {
            "Id", "TaskId", "Description", "AgentType", "Model", "IsBackground", "Depth", "ParentId", "Status",
            "StartedAt", "DurationMs", "Tokens", "ToolUses", "Activity", "Result",
        })
        {
            Assert.NotNull(typeof(AgentInfo).GetProperty(member));
        }
        Assert.True(typeof(ChatObservableObject).IsAssignableFrom(typeof(AgentInfo)));
        Assert.Empty(typeof(AgentInfo).GetConstructors()); // only the conversation makes them
        Assert.Equal(new[] { "Running", "Completed", "Failed", "Stopped" }, System.Enum.GetNames(typeof(AgentStatus)));
        Assert.Equal(typeof(System.Collections.ObjectModel.ObservableCollection<AgentInfo>), conversation.GetProperty("Agents")!.PropertyType);
        Assert.Equal(typeof(int), conversation.GetProperty("RunningAgents")!.PropertyType);

        // the texts of 0.4.0
        foreach (var text in new[]
        {
            "FileTooBig", "FileNotSupported", "TooManyFiles", "FileUploading", "AttachableFiles", "AgentsChip",
            "AgentsChipOne", "ContextRingTip", "ContextRingHint", "AgentMapTitle", "AgentMapSubtitle", "AgentMapSubtitleOne",
            "AgentMain", "AgentSpawnedByMain", "AgentSpawnedBy", "AgentRunning", "AgentFinished", "AgentFailed",
            "AgentStopped", "AgentBackground", "AgentNoResult", "AgentTokens", "AgentContextTokens", "Back",
        })
        {
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        }

        // attached files (0.4.0)
        foreach (var type in new[]
        {
            "ClaudeVisualChat.ChatFile", "ClaudeVisualChat.ChatFileKind", "ClaudeVisualChat.AddFileResult",
            "ClaudeCliProtocol.AttachedFileLine",
        })
        {
            Assert.Contains(type, names);
        }
        foreach (var member in new[] { "Files", "MaxFiles", "MaxFileBytes", "AddFileAsync", "AddFile", "RemoveFile" })
            Assert.True(conversation.GetMember(member).Length > 0, "ChatConversation." + member);
        foreach (var member in new[] { "Name", "Size", "MediaType", "Kind", "LocalPath", "Content", "Progress", "RemotePath" })
            Assert.NotNull(typeof(ChatFile).GetProperty(member));
        Assert.True(typeof(ChatObservableObject).IsAssignableFrom(typeof(ChatFile)));
        Assert.Equal(typeof(System.Collections.Generic.IReadOnlyList<ChatFile>), typeof(MessageSubmittedEventArgs).GetProperty("Files")?.PropertyType);
        Assert.Equal(typeof(System.Collections.Generic.IReadOnlyList<ChatFile>), typeof(UserMessageItem).GetProperty("Files")?.PropertyType);
        Assert.NotNull(typeof(UserMessageItem).GetConstructor(new[]
        {
            typeof(string), typeof(System.Collections.Generic.IReadOnlyList<ChatImage>), typeof(System.Collections.Generic.IReadOnlyList<ChatFile>),
        }));
        Assert.NotNull(typeof(MessageSubmittedEventArgs).GetConstructor(new[] { typeof(string), typeof(System.Collections.Generic.IReadOnlyList<ChatImage>) }));
        Assert.Empty(typeof(ChatFile).GetConstructors()); // only the conversation makes them
        Assert.Equal(new[] { "Pdf", "Text", "Csv" }, System.Enum.GetNames(typeof(ChatFileKind)));
        Assert.Equal(new[] { "Added", "TooMany", "TooBig", "NotSupported" }, System.Enum.GetNames(typeof(AddFileResult)));
        Assert.Equal(typeof(System.Threading.Tasks.Task<AddFileResult>), conversation.GetMethod("AddFileAsync")!.ReturnType);
        var line = typeof(ClaudeCliProtocol.AttachedFileLine);
        Assert.NotNull(line.GetMethod("Format"));
        Assert.NotNull(line.GetMethod("Split"));

        var send = typeof(ClaudeVisualChat.Protocol.StdinMessages);
        foreach (var method in new[] { "ApplyEffort", "GetSettings", "GetContextUsage", "RemoteControl", "GetChromeStatus", "Initialize" })
            Assert.NotNull(send.GetMethod(method));
        Assert.NotNull(send.GetMethod("UserMessage", new[] { typeof(string), typeof(System.Collections.Generic.IReadOnlyList<ChatImage>) }));

        // the models come from the conversation now
        var view = typeof(ClaudeVisualChat.Controls.ClaudeChatView);
        Assert.Null(view.GetProperty("AvailableModels"));
        Assert.Null(view.GetField("AvailableModelsProperty"));
        Assert.NotNull(view.GetProperty("AvailableModes"));
    }

    [Fact]
    public void The_meta_line_and_the_copy_command_exist()
    {
        // the line the conversation says about its own commands (0.6.0): public, with a text that cannot be changed from outside
        var meta = PublicTypes().SingleOrDefault(t => t.FullName == "ClaudeVisualChat.MetaLineItem");
        Assert.NotNull(meta);
        Assert.True(meta!.IsSealed);
        Assert.True(typeof(ChatItem).IsAssignableFrom(meta));
        Assert.NotNull(meta.GetConstructor(new[] { typeof(string) }));
        var text = meta.GetProperty("Text");
        Assert.Equal(typeof(string), text?.PropertyType);
        Assert.Null(text!.SetMethod);
        Assert.Contains("copy", ChatConversation.LocalCommands);

        // the copy and what it says stay between the conversation and its view
        var conversation = typeof(ChatConversation);
        Assert.Null(conversation.GetEvent("CopyRequested"));
        Assert.Null(conversation.GetMethod("ReportCopy"));
        Assert.Null(conversation.GetProperty("Strings"));
        foreach (var name in new[] { "CommandCopyDescription", "CopyDone", "CopyNothing", "CopyOnly", "CopyOnlyOne", "CopyUsage", "CopyFailed", "CopyWaiting", "CopyCancelled" })
        {
            var property = typeof(ChatStrings).GetProperty(name);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
    }

    [Fact]
    public void The_title_tasks_and_the_chip_and_main_card_texts_of_0_6_0_exist()
    {
        var title = typeof(ChatConversation).GetProperty("Title");
        Assert.Equal(typeof(string), title?.PropertyType);
        Assert.NotNull(title!.SetMethod);
        Assert.True(title.SetMethod!.IsPublic); // the host sets it
        Assert.Contains("tasks", ChatConversation.LocalCommands);
        Assert.Contains("bashes", ChatConversation.LocalCommands);
        foreach (var name in new[]
        {
            "CommandTasksDescription", "AgentsChipWaitingTip", "AgentsChipRunningTip", "AgentsChipFailedTip", "AgentsChipIdleTip",
            "AgentThisSession", "AgentMainWorking", "AgentMainIdle", "AgentCountWaiting", "AgentCountRunning", "AgentCountFinished",
            "AgentCountFailed", "AgentCountStopped",
        })
        {
            var property = typeof(ChatStrings).GetProperty(name);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
        Assert.NotNull(typeof(ChatStrings).GetProperty("AgentMain")); // it stays: the API only grows
    }

    [Fact]
    public void The_queue_of_messages_sent_while_claude_works_exists()
    {
        // the messages held until the claude takes them (0.6.0): a list the host can read and follow, not replace
        var queued = typeof(ChatConversation).GetProperty("QueuedMessages");
        Assert.Equal(typeof(System.Collections.ObjectModel.ObservableCollection<UserMessageItem>), queued?.PropertyType);
        Assert.Null(queued!.SetMethod);

        // each message sent has a uuid, which the new overload writes for the claude to tell what became of it; the old one stays
        var uuid = typeof(MessageSubmittedEventArgs).GetProperty("Uuid");
        Assert.Equal(typeof(string), uuid?.PropertyType);
        Assert.Null(uuid!.SetMethod);
        var send = typeof(ClaudeVisualChat.Protocol.StdinMessages);
        Assert.Equal(typeof(string), send.GetMethod("UserMessage", new[] { typeof(MessageSubmittedEventArgs) })?.ReturnType);
        Assert.NotNull(send.GetMethod("UserMessage", new[] { typeof(string), typeof(System.Collections.Generic.IReadOnlyList<ChatImage>) }));

        // what the claude says of it: command_lifecycle
        var lifecycle = PublicTypes().SingleOrDefault(t => t.FullName == "ClaudeCliProtocol.CommandLifecycle");
        Assert.NotNull(lifecycle);
        Assert.True(typeof(ClaudeCliProtocol.ClaudeEvent).IsAssignableFrom(lifecycle));
        Assert.NotNull(lifecycle!.GetConstructor(new[] { typeof(string), typeof(string), typeof(bool) }));
        Assert.Equal(typeof(string), lifecycle.GetProperty("CommandUuid")?.PropertyType);
        Assert.Equal(typeof(string), lifecycle.GetProperty("State")?.PropertyType);
        Assert.Equal(typeof(bool), lifecycle.GetProperty("RanAhead")?.PropertyType);

        // the held notice is the conversation's business, and so is the list in the view
        Assert.Null(typeof(UserMessageItem).GetProperty("QueuedNotice"));
        Assert.DoesNotContain("ClaudeVisualChat.Controls.QueuedMessageList", PublicTypes().Select(t => t.FullName));
        foreach (var name in new[] { "YouQueued", "MessageQueued", "RanAtOnce" })
        {
            var property = typeof(ChatStrings).GetProperty(name);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
    }

    [Fact]
    public void The_thinking_tokens_and_the_compaction_card_api()
    {
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.Contains("ClaudeVisualChat.CompactionItem", names);
        Assert.Contains("ClaudeCliProtocol.ThinkingTokens", names);
        Assert.True(typeof(CompactionItem).IsSealed && typeof(ChatItem).IsAssignableFrom(typeof(CompactionItem)));
        // the controls and the count are the library's own
        Assert.DoesNotContain("ClaudeVisualChat.Controls.CompactionCard", names);
        Assert.DoesNotContain("ClaudeVisualChat.Controls.ThinkingLabel", names);
        Assert.DoesNotContain("ClaudeVisualChat.TokenCountUp", names);

        var estimate = typeof(ThinkingItem).GetProperty("EstimatedTokens");
        Assert.Equal(typeof(long?), estimate?.PropertyType);
        Assert.Null(estimate!.GetSetMethod());                               // the conversation sets it, not the host

        Assert.Equal(typeof(string), typeof(CompactionItem).GetProperty("Trigger")?.PropertyType);
        Assert.Equal(typeof(long?), typeof(CompactionItem).GetProperty("TokensBefore")?.PropertyType);
        Assert.Equal(typeof(string), typeof(CompactionItem).GetProperty("Summary")?.PropertyType);
        Assert.Equal(typeof(bool), typeof(CompactionItem).GetProperty("IsExpanded")?.PropertyType);

        foreach (var (type, name, kind) in new[]
        {
            (typeof(CompactionItem), "Trigger", typeof(string)), (typeof(CompactionItem), "TokensBefore", typeof(long?)),
            (typeof(ClaudeCliProtocol.SystemNotice), "Trigger", typeof(string)),
            (typeof(ClaudeCliProtocol.SystemNotice), "PreTokens", typeof(long?)),
            (typeof(ClaudeCliProtocol.SystemNotice), "PostTokens", typeof(long?)),
            (typeof(ClaudeCliProtocol.UserBlock), "IsSynthetic", typeof(bool)),
            (typeof(ClaudeCliProtocol.UserBlock), "Uuid", typeof(string)),
            (typeof(ClaudeCliProtocol.UserBlock), "IsQueuedCommand", typeof(bool)),
            (typeof(ClaudeCliProtocol.AssistantBlock), "IsSynthetic", typeof(bool)),
            (typeof(ClaudeCliProtocol.AssistantBlock), "Supersedes", typeof(System.Collections.Generic.IReadOnlyList<string>)),
            (typeof(ClaudeCliProtocol.BlockDelta), "EstimatedTokens", typeof(long?)),
        })
        {
            var property = type.GetProperty(name);
            Assert.Equal(kind, property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
        Assert.Equal(typeof(long), typeof(ClaudeCliProtocol.ThinkingTokens).GetProperty("EstimatedTokens")?.PropertyType);

        foreach (var text in new[] { "ThinkingNow", "ThinkingTokensEstimate", "CompactedChat", "CompactedChatShort", "CompactionNoSummary" })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
        Assert.Contains("Compacted", System.Enum.GetNames(typeof(NoticeKind)));   // nothing public goes
    }

    [Fact]
    public void The_message_started_event_api()
    {
        var started = typeof(ClaudeCliProtocol.MessageStarted);
        Assert.Contains("ClaudeCliProtocol.MessageStarted", PublicTypes().Select(t => t.FullName));
        Assert.True(started.IsSealed && typeof(ClaudeCliProtocol.ClaudeEvent).IsAssignableFrom(started));
        Assert.NotNull(started.GetConstructor(new[] { typeof(string), typeof(string) }));
        Assert.Equal(typeof(string), started.GetProperty("MessageId")?.PropertyType);
        Assert.Equal(typeof(string), started.GetProperty("ParentToolUseId")?.PropertyType);
    }

    [Fact]
    public void The_live_output_api_of_a_running_command()
    {
        // the output of a command so far (0.8.0): a host event, its arguments, the line to send and what the call carries
        var conversation = typeof(ChatConversation);
        Assert.Equal(typeof(System.EventHandler<TaskOutputRequestedEventArgs>), conversation.GetEvent("TaskOutputRequested")?.EventHandlerType);
        var args = typeof(TaskOutputRequestedEventArgs);
        Assert.Contains("ClaudeVisualChat.TaskOutputRequestedEventArgs", PublicTypes().Select(t => t.FullName));
        Assert.True(args.IsSealed && typeof(System.EventArgs).IsAssignableFrom(args));
        Assert.NotNull(args.GetConstructor(new[] { typeof(string), typeof(string) }));
        foreach (var name in new[] { "TaskId", "ToolUseId" })
        {
            Assert.Equal(typeof(string), args.GetProperty(name)?.PropertyType);
            Assert.Null(args.GetProperty(name)!.SetMethod);
        }
        var requestId = args.GetProperty("RequestId");
        Assert.Equal(typeof(string), requestId?.PropertyType);
        Assert.True(requestId!.SetMethod!.IsPublic); // the host sets it

        var send = typeof(ClaudeVisualChat.Protocol.StdinMessages);
        Assert.Equal(typeof(string), send.GetMethod("GetTaskOutput", new[] { typeof(string), typeof(string) })?.ReturnType);

        var live = typeof(ToolCallItem).GetProperty("LiveOutput");
        Assert.Equal(typeof(string), live?.PropertyType);
        Assert.False(live!.SetMethod!.IsPublic); // the conversation sets it
        Assert.Null(typeof(ToolCallItem).GetProperty("LiveOutputBytes"));
        Assert.Null(typeof(ToolCallItem).GetProperty("LiveOutputTruncated"));

        var backgrounded = typeof(ClaudeCliProtocol.AgentTaskUpdated).GetProperty("IsBackgrounded");
        Assert.Equal(typeof(bool?), backgrounded?.PropertyType);
        Assert.Contains(backgrounded!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        Assert.NotNull(typeof(ClaudeCliProtocol.AgentTaskUpdated).GetConstructor(new[] { typeof(string), typeof(string) })); // no new positional parameter

        // the asking and the text it keeps stay internal
        foreach (var member in new[] { "CanRequestTaskOutput", "RequestTaskOutput" })
            Assert.Empty(conversation.GetMember(member));
        Assert.DoesNotContain("ClaudeVisualChat.LiveOutputText", PublicTypes().Select(t => t.FullName));

        // the box under the command's card: its texts; the size it writes stays internal
        foreach (var text in new[] { "LiveOutputHeader", "LiveOutputLabel", "LiveOutputEnd" })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
        Assert.Empty(typeof(ChatStrings).GetMember("FormatByteSize"));
    }

    [Fact]
    public void The_divider_and_the_informational_line_api()
    {
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.Contains("ClaudeVisualChat.DividerItem", names);
        Assert.Contains("ClaudeCliProtocol.Informational", names);
        Assert.True(typeof(DividerItem).IsSealed && typeof(ChatItem).IsAssignableFrom(typeof(DividerItem)));
        Assert.True(typeof(ClaudeCliProtocol.ClaudeEvent).IsAssignableFrom(typeof(ClaudeCliProtocol.Informational)));
        Assert.DoesNotContain("ClaudeVisualChat.Controls.DividerLine", names);       // the control is the library's own

        Assert.Equal(typeof(string), typeof(DividerItem).GetProperty("Text")?.PropertyType);
        Assert.Null(typeof(DividerItem).GetProperty("Text")!.SetMethod);
        Assert.Equal(typeof(string), typeof(DividerItem).GetProperty("ShortText")?.PropertyType);
        Assert.Null(typeof(DividerItem).GetProperty("ShortText")!.SetMethod);
        Assert.Equal(typeof(bool), typeof(DividerItem).GetProperty("IsOpen")?.PropertyType);
        Assert.Equal(typeof(string), typeof(ClaudeCliProtocol.Informational).GetProperty("Level")?.PropertyType);
        Assert.Equal(typeof(string), typeof(ClaudeCliProtocol.Informational).GetProperty("Text")?.PropertyType);

        foreach (var text in new[] { "SwitchedTo", "SwitchedModel" })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
    }

    [Fact]
    public void The_working_line_has_its_names()
    {
        Assert.Equal(typeof(string), typeof(ChatConversation).GetProperty("Status")?.PropertyType);
        Assert.False(typeof(ChatConversation).GetProperty("Status")!.SetMethod!.IsPublic);  // the claude says it, the host reads it
        Assert.Equal(typeof(bool), typeof(ChatConversation).GetProperty("IsRunningStartupHooks")?.PropertyType);
        Assert.Null(typeof(ChatConversation).GetProperty("IsRunningStartupHooks")!.SetMethod);

        var started = typeof(ClaudeCliProtocol.HookStarted);
        Assert.Equal(typeof(string), started.GetProperty("HookId")?.PropertyType);
        Assert.Equal(typeof(string), started.GetProperty("HookEvent")?.PropertyType);
        Assert.True(typeof(ClaudeCliProtocol.ClaudeEvent).IsAssignableFrom(started));
        Assert.Equal(typeof(string), typeof(ClaudeCliProtocol.HookFinished).GetProperty("HookId")?.PropertyType);

        var view = typeof(ClaudeVisualChat.Controls.ClaudeChatView);
        Assert.Equal(typeof(System.Collections.Generic.IReadOnlyList<string>), view.GetProperty("SpinnerVerbs")?.PropertyType);
        Assert.Equal(typeof(bool), view.GetProperty("SpinnerVerbsReplace")?.PropertyType);
        Assert.Equal(typeof(bool), view.GetProperty("ReduceMotion")?.PropertyType);
        foreach (var field in new[] { "SpinnerVerbsProperty", "SpinnerVerbsReplaceProperty", "ReduceMotionProperty" })
            Assert.NotNull(view.GetField(field));

        var verbs = typeof(ChatStrings).GetProperty("WorkingVerbs");
        Assert.Equal(typeof(System.Collections.Generic.IReadOnlyList<string>), verbs?.PropertyType);
        Assert.Contains(verbs!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        foreach (var text in new[] { "CompactingLine", "CompactingAnnouncement", "StartupHooksLine", "WorkingAnnouncement", "Working" })
            Assert.Equal(typeof(string), typeof(ChatStrings).GetProperty(text)?.PropertyType);
        Assert.DoesNotContain("ClaudeVisualChat.Controls.WorkingIndicator", PublicTypes().Select(t => t.FullName)); // drawn by the view
    }

    [Fact]
    public void The_ctrl_enter_to_send_api_exists_and_the_recall_and_focus_view_pieces_stay_internal()
    {
        // the extension's useCtrlEnterToSend (0.6.0): a property of the view, off by default
        var view = typeof(ClaudeVisualChat.Controls.ClaudeChatView);
        var property = view.GetProperty("UseCtrlEnterToSend");
        Assert.Equal(typeof(bool), property?.PropertyType);
        Assert.True(property!.SetMethod!.IsPublic);
        var field = view.GetField("UseCtrlEnterToSendProperty");
        Assert.Equal(typeof(Avalonia.StyledProperty<bool>), field?.FieldType);
        Assert.False(((Avalonia.StyledProperty<bool>)field!.GetValue(null)!).GetDefaultValue(view));
        // the Focus view's toggle is wired inside the library; the recall of prompts is the reply box's
        Assert.Null(view.GetEvent("FocusViewToggleRequested", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
        Assert.NotNull(view.GetEvent("FocusViewToggleRequested", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance));
        Assert.Null(typeof(ChatConversation).GetMethod("RecallablePrompts", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
        Assert.Null(typeof(UserMessageItem).GetProperty("IsUserPrompt", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
    }

    [Fact]
    public void The_pin_prompt_and_escape_stops_claude_api_exists()
    {
        var view = typeof(ClaudeVisualChat.Controls.ClaudeChatView);
        foreach (var name in new[] { "PinPrompt", "EscapeStopsClaude" })
        {
            var property = view.GetProperty(name);
            Assert.Equal(typeof(bool), property?.PropertyType);
            Assert.True(property!.SetMethod!.IsPublic);
            var field = view.GetField(name + "Property");
            Assert.Equal(typeof(Avalonia.StyledProperty<bool>), field?.FieldType);
            Assert.True(((Avalonia.StyledProperty<bool>)field!.GetValue(null)!).GetDefaultValue(view));
        }
    }

    [Fact]
    public void The_external_message_api()
    {
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.Contains("ClaudeVisualChat.ExternalMessageItem", names);
        Assert.Contains("ClaudeCliProtocol.MessageOrigin", names);
        Assert.True(typeof(ExternalMessageItem).IsSealed && typeof(ChatItem).IsAssignableFrom(typeof(ExternalMessageItem)));
        Assert.False(typeof(UserMessageItem).IsAssignableFrom(typeof(ExternalMessageItem)));   // it is no prompt
        // the reader is the protocol package's, public there since it left this library (0.12.0); the card is this library's own
        Assert.Contains("ClaudeCliProtocol.TaggedMessage", names);
        Assert.Contains("ClaudeCliProtocol.TaggedSection", names);
        Assert.DoesNotContain("ClaudeVisualChat.Controls.ExternalMessageCard", names);

        foreach (var (name, kind) in new[]
        {
            ("Kind", typeof(string)), ("Sender", typeof(string)), ("SenderName", typeof(string)), ("Preview", typeof(string)),
            ("Body", typeof(string)), ("Attributes", typeof(IReadOnlyList<KeyValuePair<string, string>>)), ("IsExpanded", typeof(bool)),
        })
            Assert.Equal(kind, typeof(ExternalMessageItem).GetProperty(name)?.PropertyType);
        Assert.Null(typeof(ExternalMessageItem).GetProperty("Kind")!.SetMethod);
        foreach (var name in new[] { "Sender", "SenderName", "Preview", "Body", "Attributes" })
            Assert.Contains(typeof(ExternalMessageItem).GetProperty(name)!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
        Assert.NotNull(typeof(ExternalMessageItem).GetConstructor(new[] { typeof(string) }));

        var origin = typeof(ClaudeCliProtocol.MessageOrigin);
        Assert.Equal(typeof(string), origin.GetProperty("Kind")?.PropertyType);
        foreach (var name in new[] { "Name", "SenderTaskId", "Subkind" })
        {
            Assert.Equal(typeof(string), origin.GetProperty(name)?.PropertyType);
            Assert.Contains(origin.GetProperty(name)!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
        }
        var userBlock = typeof(ClaudeCliProtocol.UserBlock).GetProperty("Origin");
        Assert.Equal(origin, userBlock?.PropertyType);
        Assert.Contains(userBlock!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");   // the record grew by an init property
        Assert.Equal(5, typeof(ClaudeCliProtocol.UserBlock).GetConstructors().Single().GetParameters().Length);          // and not by a parameter

        foreach (var text in new[]
        {
            "MessageFromPeer", "MessageFromChannel", "MessageFromSender", "SenderNotRecorded", "TaggedNothing", "TaggedTaskId", "TaggedToolUseId",
            "TaggedTaskType", "TaggedOutputFile", "TaggedStatus", "TaggedSummary", "TaggedNote", "TaggedEvent", "TaggedResult", "TaggedUsage",
            "TaggedWorktree", "TaggedTokens", "TaggedToolUses", "TaggedDuration", "TaggedPath", "TaggedBranch", "TaggedOtherText",
            "TaggedAfterNotification", "TaggedOutput", "TaggedErrorOutput", "TaggedExitCode", "TaggedTeammateMessage", "TaggedTerminalOutput",
            "TaggedTerminalError", "TaggedAutonomousPrompt", "TaggedMcpResourceUpdate", "TaggedMcpPollingUpdate", "TaggedCommandCaveat",
        })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
    }

    [Fact]
    public void The_inline_pastes_api_exists_and_the_helpers_stay_internal()
    {
        // the long pastes of a message (0.6.0): a list the host can read, set only when the event is made, and the line that carries it
        var pastes = typeof(MessageSubmittedEventArgs).GetProperty("InlinePastes");
        Assert.Equal(typeof(System.Collections.Generic.IReadOnlyList<string>), pastes?.PropertyType);
        Assert.Contains(pastes!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        Assert.Equal(2, typeof(MessageSubmittedEventArgs).GetConstructors().Max(c => c.GetParameters().Length)); // no new positional parameter
        Assert.Empty(new MessageSubmittedEventArgs("x").InlinePastes);

        // the cleaning and the memory of the pastes are the box's, and the conversation's Submit has the one signature
        Assert.False(Library.GetType("ClaudeVisualChat.InvisibleCharacters")!.IsPublic);
        Assert.False(Library.GetType("ClaudeVisualChat.LongPastes")!.IsPublic);
        Assert.Single(typeof(ChatConversation).GetMethods(), m => m.Name == "Submit");
        Assert.Null(typeof(ChatConversation).GetMethod("SubmitWithPastes"));
    }

    [Fact]
    public void The_context_and_account_api_of_the_modals_exists()
    {
        // "Context usage" and "Account & Usage" (0.6.0): the new figures are init-only properties, not new positional parameters
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        foreach (var type in new[] { "ClaudeCliProtocol.ContextFile", "ClaudeCliProtocol.ContextAgent", "ClaudeCliProtocol.AccountInfo" })
            Assert.Contains(type, names);
        foreach (var (owner, member, kind) in new[]
        {
            (typeof(ContextUsage), "Model", typeof(string)),
            (typeof(ContextUsage), "MemoryFiles", typeof(System.Collections.Generic.IReadOnlyList<ContextFile>)),
            (typeof(ContextUsage), "Agents", typeof(System.Collections.Generic.IReadOnlyList<ContextAgent>)),
            (typeof(UsageWindow), "Model", typeof(string)),
        })
        {
            var property = owner.GetProperty(member);
            Assert.Equal(kind, property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
        Assert.Equal(4, typeof(ContextUsage).GetConstructors().Max(c => c.GetParameters().Length)); // no new positional parameter
        Assert.Equal(3, typeof(UsageWindow).GetConstructors().Max(c => c.GetParameters().Length));
        Assert.Equal(new[] { "Path", "Tokens" }, typeof(ContextFile).GetConstructors().Single().GetParameters().Select(p => p.Name).ToArray());
        Assert.Equal(new[] { "Name", "Tokens" }, typeof(ContextAgent).GetConstructors().Single().GetParameters().Select(p => p.Name).ToArray());
        Assert.Equal(
            new[] { "AuthMethod", "Email", "Organization", "Plan" },
            typeof(AccountInfo).GetConstructors().Single().GetParameters().Select(p => p.Name).ToArray());

        // the conversation's: read only from outside
        foreach (var (member, kind) in new[] { ("Account", typeof(AccountInfo)), ("SessionCostUsd", typeof(double)), ("SessionDurationMs", typeof(long)), ("SessionApiDurationMs", typeof(long)) })
        {
            var property = typeof(ChatConversation).GetProperty(member);
            Assert.Equal(kind, property?.PropertyType);
            Assert.True(property!.GetMethod!.IsPublic, member);
            Assert.True(property.SetMethod == null || !property.SetMethod.IsPublic, member);
        }

        // the controls, the failure lines and the figures behind the modals stay internal
        Assert.False(Library.GetType("ClaudeVisualChat.Controls.FocusReturn")!.IsPublic);
        Assert.False(Library.GetType("ClaudeVisualChat.Controls.ContextPanel")!.IsPublic);
        Assert.False(Library.GetType("ClaudeVisualChat.Controls.UsagePanel")!.IsPublic);
        Assert.False(typeof(ChatConversation).GetProperty("ContextError", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetMethod!.IsPublic);

        // the texts, init only
        foreach (var text in new[]
        {
            "ContextHeader", "ContextColumnCategory", "ContextColumnTokens", "ContextColumnUsage", "ContextShareTiny", "ContextMemoryFiles",
            "ContextCustomAgents", "ContextLoading", "ContextFailed", "AccountUsageTitle", "AccountSection", "AccountUsageSection",
            "AccountAuthMethod", "AccountEmail", "AccountOrganization", "AccountPlan", "UsageBarSession", "UsageBarWeekly",
            "UsageBarWeeklySonnet", "UsageBarWeeklyModel", "UsageResetsIn", "UsageResetsSoon", "UsageTotalCost", "UsageTotalApiDuration",
            "UsageNoPlanLimits", "UsageTotalWallDuration", "AuthClaudeAi", "AuthApiKey", "AuthBedrock", "AuthVertex", "AuthFoundry", "AuthGateway", "AuthThirdParty", "UsageManage", "UsageLoading", "UsageFailed", "UsageRetry",
        })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }

        // the bookmarks panel (0.6.0): the conversation's list and the view's two methods; the panel itself stays internal
        var bookmarks = typeof(ChatConversation).GetProperty("Bookmarks");
        Assert.True(typeof(System.Collections.Generic.IReadOnlyList<AssistantTextItem>).IsAssignableFrom(bookmarks?.PropertyType));
        Assert.True(typeof(System.Collections.Specialized.INotifyCollectionChanged).IsAssignableFrom(bookmarks!.PropertyType));
        Assert.Null(bookmarks.SetMethod?.IsPublic == true ? bookmarks.SetMethod : null); // read only
        foreach (var method in new[] { "ShowBookmarks", "HideBookmarks" })
        {
            var info = typeof(ClaudeVisualChat.Controls.ClaudeChatView).GetMethod(method, System.Type.EmptyTypes);
            Assert.Equal(typeof(void), info?.ReturnType);
        }
        Assert.False(Library.GetType("ClaudeVisualChat.Controls.BookmarksPanel")!.IsPublic);
        Assert.Empty(typeof(ChatConversation).GetMember("ToggleBookmark", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
        foreach (var text in new[]
        {
            "PaletteBookmarks", "PaletteBookmarksTip", "BookmarksTitle", "BookmarksEmpty", "BookmarksSelectHint", "BookmarkShowInConversation",
            "BookmarkNotShown", "BookmarkResize", "AgoJustNow", "AgoMinutes", "AgoHours", "AgoDays",
        })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }

        // the events of the protocol
        Assert.Contains("ClaudeCliProtocol.AccountReported", names);
        Assert.NotNull(typeof(ClaudeCliProtocol.ControlAcknowledged).GetProperty("Error"));
        var apiTime = typeof(ClaudeCliProtocol.TurnCompleted).GetProperty("ApiDurationMs");
        Assert.Equal(typeof(long?), apiTime?.PropertyType);
        Assert.Contains(apiTime!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        Assert.Equal(6, typeof(ClaudeCliProtocol.TurnCompleted).GetConstructors().Max(c => c.GetParameters().Length)); // no new positional parameter
        Assert.Equal(3, typeof(ClaudeCliProtocol.ControlAcknowledged).GetConstructors().Max(c => c.GetParameters().Length));
    }

    [Fact]
    public void The_context_lines_and_screen_reader_texts_are_public_and_the_pieces_behind_them_are_not()
    {
        // a message read from a session file carries the lines the IDE sent along (0.6.0)
        var context = typeof(UserMessageItem).GetProperty("Context");
        Assert.Equal(typeof(System.Collections.Generic.IReadOnlyList<MessageContext>), context?.PropertyType);
        Assert.Contains(context!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        Assert.True(typeof(MessageContext).IsPublic);
        foreach (var name in new[] { "Kind", "Label", "Content" })
            Assert.Equal(typeof(string), typeof(MessageContext).GetProperty(name)?.PropertyType);
        Assert.Null(typeof(MessageContext).GetProperty("IsExpanded", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));

        var exported = PublicTypes().Select(t => t.FullName).ToList();
        foreach (var hidden in new[] { "LiveAnnouncer", "AnnouncementFeed", "MessageContextLines" })
            Assert.DoesNotContain("ClaudeVisualChat.Controls." + hidden, exported);
        Assert.Contains("ClaudeCliProtocol.IdeContextBlock", exported); // the protocol package's, public since its 0.2.0
        Assert.DoesNotContain("ClaudeCliProtocol.IdeContextBlockReader", exported);

        foreach (var name in new[]
        {
            "ContextTerminal", "ContextBrowserTab", "ContextBrowserTabBare", "ContextBrowserInstructions", "ContextSelection", "ContextNone",
            "ContextCaptionTerminal", "ContextCaptionBrowserTab", "ContextCaptionBrowserInstructions", "ContextCaptionSelection",
            "You", "YouSaid", "Claude", "ClaudeThinking", "ClaudeTool", "AnnounceWorking", "AnnounceReady", "AnnounceCompacting",
            "AnnounceStartupHooks", "AnnouncePermission", "AnnounceQuestion", "AnnouncePlan", "AnnounceError", "AnnounceReply",
            "AnnounceCodeBlock", "AnnounceCodeBlockOne",
        })
        {
            var property = typeof(ChatStrings).GetProperty(name);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
        }
    }

    [Fact]
    public void The_error_messages_of_notices_and_turns_are_public_init_only_strings()
    {
        // the claude's own words for a failed turn or a retry, which screen readers hear (0.6.0)
        foreach (var (type, name) in new[]
        {
            (typeof(NoticeItem), "Message"),
            (typeof(ClaudeCliProtocol.TurnCompleted), "ErrorMessage"),
            (typeof(ClaudeCliProtocol.SystemNotice), "ErrorMessage"),
        })
        {
            var property = type.GetProperty(name);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.True(property!.GetMethod!.IsPublic);
            Assert.Contains(property.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
    }

    [Fact]
    public void The_auth_conflict_api_exists()
    {
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.Contains("ClaudeCliProtocol.AuthConflict", names);
        Assert.Contains("ClaudeCliProtocol.AuthConflictReported", names);
        Assert.Equal(new[] { "TokenSource", "ApiKeySource" },
            typeof(AuthConflict).GetConstructors().Single().GetParameters().Select(p => p.Name).ToArray());
        Assert.Equal(typeof(AuthConflict), typeof(ChatConversation).GetProperty("AuthConflict")?.PropertyType);
        Assert.True(typeof(ChatConversation).GetProperty("AuthConflict")!.SetMethod?.IsPublic != true); // read only from outside
        var key = typeof(ChatConversation).GetProperty("DismissedAuthConflictKey");
        Assert.Equal(typeof(string), key?.PropertyType);
        Assert.True(key!.SetMethod!.IsPublic);
        Assert.NotNull(typeof(ChatConversation).GetMethod("DismissAuthConflict", System.Type.EmptyTypes));
        foreach (var text in new[]
        {
            "AuthConflictNotUsing", "AuthConflictBoth", "AuthConflictKeepOne", "AuthConflictLogout", "AuthSourceClaudeAi",
            "AuthSourceProfile", "AuthSourceLoginKey", "AuthSourceKeyHelper", "DismissWarning",
        })
        {
            var property = typeof(ChatStrings).GetProperty(text);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }
        Assert.False(Library.GetType("ClaudeVisualChat.Controls.AuthConflictBanner")!.IsPublic);
    }

    [Fact]
    public void The_peer_hold_api()
    {
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.Contains("ClaudeVisualChat.PeerHoldItem", names);
        Assert.Contains("ClaudeCliProtocol.PeerMessageHold", names);
        Assert.True(typeof(PeerHoldItem).IsSealed && typeof(ChatItem).IsAssignableFrom(typeof(PeerHoldItem)));
        Assert.Equal(typeof(string), typeof(PeerHoldItem).GetProperty("Text")?.PropertyType);
        Assert.Null(typeof(PeerHoldItem).GetProperty("Text")!.SetMethod);
        Assert.Equal(typeof(bool), typeof(PeerHoldItem).GetProperty("PointsToUserSettings")?.PropertyType);
        Assert.Null(typeof(PeerHoldItem).GetProperty("PointsToUserSettings")!.SetMethod);

        var hold = typeof(ClaudeCliProtocol.PeerMessageHold);
        Assert.True(hold.IsSealed && typeof(ClaudeCliProtocol.ClaudeEvent).IsAssignableFrom(hold));
        foreach (var name in new[] { "State", "From", "MessageUuid", "FromName", "Cause", "Outcome" })
            Assert.Equal(typeof(string), hold.GetProperty(name)?.PropertyType);
        foreach (var name in new[] { "MessageUuid", "FromName", "Cause", "Outcome" })
            Assert.Contains(hold.GetProperty(name)!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");

        Assert.Equal(typeof(System.EventHandler), typeof(ChatConversation).GetEvent("UserSettingsFileRequested")?.EventHandlerType);

        foreach (var name in new[]
        {
            "PeerHeld", "PeerStillHeld", "PeerReleased", "PeerDropped", "PeerDroppedExpired", "PeerDroppedRefused", "PeerDroppedDiscarded",
            "PeerDroppedLimits", "UnknownSession", "PeerCallsItself", "PeerAcceptHow", "PeerExpiryNote", "PeerCauseModeMismatch",
            "PeerCauseNoMode", "PeerCauseExplicit", "PeerCauseRepo", "PeerCauseManaged", "PeerCauseInvalid", "PeerCauseOther", "PeerOpenSettings",
        })
        {
            var property = typeof(ChatStrings).GetProperty(name);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
        }
        Assert.False(Library.GetType("ClaudeVisualChat.Controls.PeerHoldLine")!.IsPublic);
    }

    [Fact]
    public void The_advisor_api()
    {
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        foreach (var name in new[]
        {
            "ClaudeCliProtocol.AdvisorOutcome", "ClaudeVisualChat.AdvisorCallItem", "ClaudeVisualChat.AdvisorResultItem",
            "ClaudeCliProtocol.AdvisorUseBlock", "ClaudeCliProtocol.AdvisorResultBlock",
        })
            Assert.Contains(name, names);
        Assert.Equal(new[] { "Reviewed", "Declined", "Unavailable" }, System.Enum.GetNames(typeof(AdvisorOutcome)));

        foreach (var item in new[] { typeof(AdvisorCallItem), typeof(AdvisorResultItem) })
        {
            Assert.True(item.IsSealed && typeof(ChatItem).IsAssignableFrom(item));
            Assert.NotNull(item.GetConstructor(new[] { typeof(string) }));
            Assert.Equal(typeof(string), item.GetProperty("ToolUseId")?.PropertyType);
            Assert.Null(item.GetProperty("ToolUseId")!.SetMethod);
        }
        var result = typeof(AdvisorResultItem);
        Assert.Equal(typeof(AdvisorOutcome), result.GetProperty("Outcome")?.PropertyType);
        Assert.Equal(typeof(string), result.GetProperty("Text")?.PropertyType);
        Assert.Equal(typeof(string), result.GetProperty("ErrorCode")?.PropertyType);
        foreach (var name in new[] { "Outcome", "Text", "ErrorCode" })
            Assert.False(result.GetProperty(name)!.SetMethod!.IsPublic); // the conversation tells them
        Assert.Equal(typeof(bool), result.GetProperty("IsExpanded")?.PropertyType);
        Assert.True(result.GetProperty("IsExpanded")!.SetMethod!.IsPublic);
        Assert.Equal(typeof(bool), result.GetProperty("CanExpand")?.PropertyType);
        Assert.Null(result.GetProperty("CanExpand")!.SetMethod);

        var use = typeof(ClaudeCliProtocol.AdvisorUseBlock);
        Assert.True(use.IsSealed && typeof(ClaudeCliProtocol.ContentBlock).IsAssignableFrom(use));
        Assert.Equal(new[] { "Id" }, use.GetConstructors().Single().GetParameters().Select(p => p.Name).ToArray());
        var verdict = typeof(ClaudeCliProtocol.AdvisorResultBlock);
        Assert.True(verdict.IsSealed && typeof(ClaudeCliProtocol.ContentBlock).IsAssignableFrom(verdict));
        Assert.Equal(new[] { "ToolUseId", "Outcome" },
            verdict.GetConstructors().Single(c => c.GetParameters().Length == 2).GetParameters().Select(p => p.Name).ToArray());
        foreach (var name in new[] { "Text", "ErrorCode" })
        {
            Assert.Equal(typeof(string), verdict.GetProperty(name)?.PropertyType);
            Assert.Contains(verdict.GetProperty(name)!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
        }

        foreach (var name in new[] { "AdvisorCall", "AdvisorReviewed", "AdvisorDeclined", "AdvisorUnavailable" })
        {
            var property = typeof(ChatStrings).GetProperty(name);
            Assert.Equal(typeof(string), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
        }
        Assert.False(typeof(ChatStrings).GetMethod("AdvisorResultLabel", BindingFlags.Instance | BindingFlags.NonPublic)!.IsPublic);
    }

    [Fact]
    public void The_ultrathink_api()
    {
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        Assert.Contains("ClaudeCliProtocol.PerTurnEffortChanged", names);
        var changed = typeof(ClaudeCliProtocol.PerTurnEffortChanged);
        Assert.True(changed.IsSealed && typeof(ClaudeCliProtocol.ClaudeEvent).IsAssignableFrom(changed));
        Assert.NotNull(changed.GetConstructor(System.Type.EmptyTypes));

        foreach (var type in new[] { typeof(ClaudeCliProtocol.SessionStarted), typeof(ClaudeCliProtocol.SettingsApplied) })
        {
            var property = type.GetProperty("UltrathinkAvailable");
            Assert.Equal(typeof(bool?), property?.PropertyType);
            Assert.Contains(property!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit"); // init only
        }

        var available = typeof(ChatConversation).GetProperty("UltrathinkAvailable");
        Assert.Equal(typeof(bool), available?.PropertyType);
        Assert.True(available!.SetMethod?.IsPublic != true); // read only from outside
        Assert.False(Library.GetType("ClaudeVisualChat.UltrathinkKeyword")!.IsPublic);
        Assert.False(Library.GetType("ClaudeVisualChat.Controls.UltrathinkMirror")!.IsPublic);
    }

    [Fact]
    public void The_background_tasks_api()
    {
        var names = PublicTypes().Select(t => t.FullName).ToHashSet();
        foreach (var name in new[]
        {
            "ClaudeVisualChat.BackgroundTaskInfo", "ClaudeVisualChat.BackgroundTaskStatus",
            "ClaudeCliProtocol.BackgroundTaskEntry", "ClaudeCliProtocol.BackgroundTasksChanged",
        })
            Assert.Contains(name, names);

        var entry = typeof(ClaudeCliProtocol.BackgroundTaskEntry);
        Assert.True(entry.IsSealed);
        Assert.Equal(new[] { "TaskId", "TaskType", "Description" }, entry.GetConstructors().Single(c => c.GetParameters().Length == 3).GetParameters().Select(p => p.Name).ToArray());
        var changed = typeof(ClaudeCliProtocol.BackgroundTasksChanged);
        Assert.True(changed.IsSealed && typeof(ClaudeCliProtocol.ClaudeEvent).IsAssignableFrom(changed));
        Assert.Equal(typeof(System.Collections.Generic.IReadOnlyList<ClaudeCliProtocol.BackgroundTaskEntry>), changed.GetProperty("Tasks")?.PropertyType);

        Assert.Equal(new[] { "Running", "Finished", "Failed", "Stopped", "Ended" }, System.Enum.GetNames(typeof(BackgroundTaskStatus)));
        var info = typeof(BackgroundTaskInfo);
        Assert.True(info.IsSealed && typeof(ChatObservableObject).IsAssignableFrom(info));
        Assert.Empty(info.GetConstructors()); // only the conversation makes them
        foreach (var (name, type) in new[]
        {
            ("TaskId", typeof(string)), ("TaskType", typeof(string)), ("Description", typeof(string)),
            ("StartedAt", typeof(System.DateTimeOffset?)), ("EndedAt", typeof(System.DateTimeOffset?)),
            ("Status", typeof(BackgroundTaskStatus)), ("IsStopping", typeof(bool)), ("StopFailed", typeof(bool)),
        })
        {
            var property = info.GetProperty(name);
            Assert.Equal(type, property?.PropertyType);
            Assert.True(property!.SetMethod?.IsPublic != true, name); // the conversation tells them
        }
        Assert.Equal(typeof(System.Collections.ObjectModel.ObservableCollection<BackgroundTaskInfo>), typeof(ChatConversation).GetProperty("BackgroundTasks")?.PropertyType);
        Assert.Null(typeof(ChatConversation).GetProperty("BackgroundTasks")!.SetMethod);

        Assert.Contains("workflows", ChatConversation.LocalCommands);
        var description = typeof(ChatStrings).GetProperty("CommandWorkflowsDescription");
        Assert.Equal(typeof(string), description?.PropertyType);
        Assert.Contains(description!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
    }

    [Fact]
    public void The_stop_a_background_task_api()
    {
        // a host event, its arguments and the line to send
        var conversation = typeof(ChatConversation);
        Assert.Equal(typeof(System.EventHandler<TaskStopRequestedEventArgs>), conversation.GetEvent("TaskStopRequested")?.EventHandlerType);
        Assert.Contains("ClaudeVisualChat.TaskStopRequestedEventArgs", PublicTypes().Select(t => t.FullName));
        var args = typeof(TaskStopRequestedEventArgs);
        Assert.True(args.IsSealed && typeof(System.EventArgs).IsAssignableFrom(args));
        Assert.NotNull(args.GetConstructor(new[] { typeof(string) }));
        Assert.Equal(typeof(string), args.GetProperty("TaskId")?.PropertyType);
        Assert.Null(args.GetProperty("TaskId")!.SetMethod);
        var requestId = args.GetProperty("RequestId");
        Assert.Equal(typeof(string), requestId?.PropertyType);
        Assert.True(requestId!.SetMethod!.IsPublic); // the host sets it
        Assert.Null(conversation.GetProperty("CanStopTasks")); // the view's, not the host's
        Assert.Null(conversation.GetMethod("RequestTaskStop"));

        var send = typeof(ClaudeVisualChat.Protocol.StdinMessages);
        Assert.Equal(typeof(string), send.GetMethod("StopTask", new[] { typeof(string), typeof(string) })?.ReturnType);

        foreach (var name in new[]
        {
            "BackgroundTasksHeaderOne", "BackgroundTasksHeaderMany", "BackgroundTasksHeaderTouchOne", "BackgroundTasksHeaderTouchMany",
            "BackgroundTaskWorkflow", "BackgroundTaskEnded", "BackgroundTaskStopping", "BackgroundTaskStopFailed",
        })
        {
            var text = typeof(ChatStrings).GetProperty(name);
            Assert.Equal(typeof(string), text?.PropertyType);
            Assert.Contains(text!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
        }

        foreach (var name in new[] { "QuestionSubmit", "QuestionNext", "QuestionHintContinue", "QuestionHintSubmit", "QuestionClose" })
        {
            var text = typeof(ChatStrings).GetProperty(name);
            Assert.Equal(typeof(string), text?.PropertyType);
            Assert.Contains(text!.SetMethod!.ReturnParameter.GetRequiredCustomModifiers(), m => m.Name == "IsExternalInit");
        }
    }

    [Fact]
    public void The_question_api_exists()
    {
        var pending = typeof(PendingPermission).GetProperty("Questions");
        Assert.Equal(typeof(IReadOnlyList<AskedQuestion>), pending?.PropertyType);
        Assert.Null(pending!.SetMethod);

        var answered = typeof(PermissionAnsweredEventArgs);
        Assert.Equal(typeof(IReadOnlyList<QuestionAnswer>), answered.GetProperty("Answers")?.PropertyType);
        Assert.NotNull(answered.GetConstructor(new[] { typeof(PendingPermission), typeof(PermissionDecision), typeof(string) }));
        Assert.NotNull(answered.GetConstructor(new[] { typeof(PendingPermission), typeof(PermissionDecision), typeof(string), typeof(IReadOnlyList<QuestionAnswer>) }));
        Assert.Equal(typeof(AnswerPermission), answered.GetMethod("ToCommand")?.ReturnType);

        var answer = typeof(ChatConversation).GetMethod("AnswerQuestions", new[] { typeof(PendingPermission), typeof(IReadOnlyList<QuestionAnswer>) });
        Assert.Equal(typeof(void), answer?.ReturnType);
    }
}
