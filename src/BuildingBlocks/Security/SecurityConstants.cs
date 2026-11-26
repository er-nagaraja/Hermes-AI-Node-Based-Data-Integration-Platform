namespace Hermes.Security;

public static class SecurityConstants
{
    public const string DefaultAudience = "hermes-api";
    public const string WorkspaceHeader = "X-Hermes-Workspace-Id";
    public const string WorkspaceClaim = "workspace_id";
    public const string WorkspaceRoleClaim = "workspace_role";
    public const string ScopeClaim = "scope";
    public const string AltScopeClaim = "scp";

    public static class Scopes
    {
        public const string Api = "hermes.api";
        public const string Workspace = "hermes.workspace";
        public const string PipelineRead = "pipeline:read";
        public const string PipelineWrite = "pipeline:write";
        public const string PipelineExecute = "pipeline:execute";
        public const string AgentChat = "agent:chat";
        public const string McpAccess = "mcp:access";
    }

    public static class WorkspaceRoles
    {
        public const string Owner = "Owner";
        public const string Editor = "Editor";
        public const string Viewer = "Viewer";
    }

    public static class Policies
    {
        public const string AuthenticatedUser = "authenticated-user";
        public const string PipelineRead = "pipeline:read";
        public const string PipelineWrite = "pipeline:write";
        public const string PipelineExecute = "pipeline:execute";
        public const string AgentChat = "agent:chat";
        public const string McpAccess = "mcp:access";
        public const string WorkspaceAdmin = "workspace:admin";
    }
}
