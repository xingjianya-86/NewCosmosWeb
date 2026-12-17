namespace NewCosmos.Constants;

/// <summary>
/// Agent 心跳上报的能力码（与 LocalOp 的 font/zerotier 并列）。Agent 与 Server 共用常量，避免字面量漂移。
/// </summary>
public static class AgentCapabilityCodes
{
    /// <summary>批量模板渲染支持按 part 下发 RemoveParagraphPlaceholders（会议记录多余成员段落整段删除）。</summary>
    public const string BatchRemoveParagraph = "batch-remove-paragraph";
}
