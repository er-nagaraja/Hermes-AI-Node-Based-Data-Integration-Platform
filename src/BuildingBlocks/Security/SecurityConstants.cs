namespace Hermes.Security;

public static class SecurityConstants
{
    public const string WorkspaceHeader = "X-Hermes-Workspace-Id";
    public const string WorkspaceClaim = "workspace_id";

    public static class Policies
    {
        public const string PipelineRead = "pipeline:read";
        public const string PipelineWrite = "pipeline:write";
        public const string PipelineExecute = "pipeline:execute";
        public const string AgentChat = "agent:chat";
        public const string McpAccess = "mcp:access";
    }
}
