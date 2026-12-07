import type { QueryClient } from '@tanstack/react-query';
import { createBrowserRouter, redirect, type LoaderFunctionArgs, type RouteObject } from 'react-router';

import { queryKeys, readSession, type Profile } from '@/api/hooks';
import { loadNamespaces } from '@/i18n/i18n';

import { AppShell, RouteError } from './AppShell';
import { HomePage } from './HomePage';

/** The features that can be switched off; a route of a feature that is off is not there at all. */
export interface FeatureFlags {
  readonly administration: boolean;
}

export const defaultFlags: FeatureFlags = { administration: true };

async function sessionOf(queryClient: QueryClient): Promise<Profile | null> {
  return queryClient.query({ queryKey: queryKeys.session, queryFn: readSession, staleTime: 30_000 });
}

/** Where a request without a session is sent: to sign in, and back to the page afterwards. */
function toSignIn(request: Request) {
  const url = new URL(request.url);
  return redirect(`/sign-in?returnTo=${encodeURIComponent(url.pathname + url.search)}`);
}

/** A signed-in user may go on; anyone else is sent to sign in, and back here afterwards. */
export function requireSession(queryClient: QueryClient) {
  return async ({ request }: LoaderFunctionArgs) => (await sessionOf(queryClient)) ?? toSignIn(request);
}

/** Only a platform administrator may go on; anyone else is sent home, or to sign in without a session. */
export function requirePlatformAdmin(queryClient: QueryClient) {
  return async ({ request }: LoaderFunctionArgs) => {
    const session = await sessionOf(queryClient);
    if (session === null) {
      return toSignIn(request);
    }

    return session.isPlatformAdmin ? session : redirect('/');
  };
}

type AdminPageName =
  | 'AdminSettingsPage'
  | 'UsersPage'
  | 'WorkspacesPage'
  | 'StatusPage'
  | 'PluginsPage'
  | 'SandboxPage'
  | 'JobsPage'
  | 'AuditPage'
  | 'QuotasPage'
  | 'ProvisioningPage';

/** The administration console's pages (FR-ADM-001…005, 007, 008), each behind the platform-admin guard. */
const adminPages: readonly (readonly [string, AdminPageName])[] = [
  ['admin', 'AdminSettingsPage'],
  ['admin/settings', 'AdminSettingsPage'],
  ['admin/users', 'UsersPage'],
  ['admin/workspaces', 'WorkspacesPage'],
  ['admin/status', 'StatusPage'],
  ['admin/plugins', 'PluginsPage'],
  ['admin/sandbox', 'SandboxPage'],
  ['admin/jobs', 'JobsPage'],
  ['admin/audit', 'AuditPage'],
  ['admin/quotas', 'QuotasPage'],
  ['admin/provisioning', 'ProvisioningPage'],
];

/**
 * The route table. Feature pages are lazy routes, so that only the shell is loaded up front; the pages behind the
 * shell need a session, and the administration pages a platform administrator.
 */
export function createRoutes(queryClient: QueryClient, flags: FeatureFlags = defaultFlags): RouteObject[] {
  const auth =
    (
      page:
        | 'SignInPage'
        | 'RegisterPage'
        | 'BootstrapPage'
        | 'ForgotPasswordPage'
        | 'ResetPasswordPage'
        | 'ConfirmEmailPage'
        | 'AcceptInvitationPage',
    ) =>
    async () => {
      const pages = await import('@/features/auth/AuthPages');
      return { Component: pages[page] };
    };
  const settings = (page: 'ProfilePage' | 'MembersPage' | 'ApiKeysPage') => async () => {
    const pages = await import('@/features/settings/SettingsPages');
    return { Component: pages[page] };
  };
  const datasets = (page: 'DatasetListPage' | 'DocumentsPage' | 'IngestionLogPage') => async () => {
    const pages = await import('@/features/datasets/DatasetPages');
    return { Component: pages[page] };
  };
  const admin = (page: AdminPageName) => async () => {
    await loadNamespaces('admin');
    if (page === 'StatusPage') {
      const { StatusPage } = await import('@/features/admin/StatusPage');
      return { Component: StatusPage };
    }
    if (page === 'QuotasPage') {
      const { QuotasPage } = await import('@/features/admin/QuotasPage');
      return { Component: QuotasPage };
    }
    if (page === 'ProvisioningPage') {
      const { ProvisioningPage } = await import('@/features/admin/ProvisioningPage');
      return { Component: ProvisioningPage };
    }

    const pages = await import('@/features/admin/AdminPages');
    return { Component: pages[page] };
  };
  const modelProviders = async () => {
    const { ModelProvidersPage } = await import('@/features/settings/ModelProvidersPage');
    return { Component: ModelProvidersPage };
  };
  const dataPages = (page: 'UsagePage' | 'DataRetentionPage') => async () => {
    const pages = await import('@/features/settings/DataPages');
    return { Component: pages[page] };
  };

  return [
    { path: '/sign-in', lazy: auth('SignInPage'), errorElement: <RouteError /> },
    { path: '/register', lazy: auth('RegisterPage'), errorElement: <RouteError /> },
    { path: '/bootstrap', lazy: auth('BootstrapPage'), errorElement: <RouteError /> },
    { path: '/forgot-password', lazy: auth('ForgotPasswordPage'), errorElement: <RouteError /> },
    { path: '/reset-password', lazy: auth('ResetPasswordPage'), errorElement: <RouteError /> },
    { path: '/confirm-email', lazy: auth('ConfirmEmailPage'), errorElement: <RouteError /> },
    { path: '/accept-invitation', lazy: auth('AcceptInvitationPage'), errorElement: <RouteError /> },
    // The public page of an agent, which an embed token opens without a session (FR-AGT-053).
    {
      path: '/public/agents/:agentId',
      lazy: async () => {
        await loadNamespaces('canvas', 'agents');
        const { PublicAgentPage } = await import('@/features/public/PublicAgentPage');
        return { Component: PublicAgentPage };
      },
      errorElement: <RouteError />,
    },
    // The public page of an assistant, which an embed token opens without a session (FR-CHAT-019).
    {
      path: '/public/assistants/:assistantId',
      lazy: async () => {
        const { PublicChatPage } = await import('@/features/public/PublicChatPage');
        return { Component: PublicChatPage };
      },
      errorElement: <RouteError />,
    },
    // The public page of a search app, which an embed token opens without a session (FR-SRCH-004).
    {
      path: '/public/search-apps/:searchAppId',
      lazy: async () => {
        const { PublicSearchPage } = await import('@/features/search/SearchPages');
        return { Component: PublicSearchPage };
      },
      errorElement: <RouteError />,
    },
    {
      path: '/',
      element: <AppShell flags={flags} />,
      loader: requireSession(queryClient),
      errorElement: <RouteError />,
      children: [
        { index: true, element: <HomePage /> },
        { path: 'profile', lazy: settings('ProfilePage') },
        { path: 'members', lazy: settings('MembersPage') },
        { path: 'api-keys', lazy: settings('ApiKeysPage') },
        { path: 'settings/models', lazy: modelProviders },
        { path: 'settings/usage', lazy: dataPages('UsagePage') },
        { path: 'settings/data', lazy: dataPages('DataRetentionPage') },
        { path: 'datasets', lazy: datasets('DatasetListPage') },
        { path: 'datasets/:datasetId', lazy: datasets('DocumentsPage') },
        {
          path: 'datasets/:datasetId/settings',
          lazy: async () => {
            const { DatasetSettingsPage } = await import('@/features/datasets/DatasetSettingsPage');
            return { Component: DatasetSettingsPage };
          },
        },
        { path: 'datasets/:datasetId/log', lazy: datasets('IngestionLogPage') },
        {
          path: 'datasets/:datasetId/documents/:documentId/chunks',
          lazy: async () => {
            const { ChunkViewerPage } = await import('@/features/datasets/ChunkViewerPage');
            return { Component: ChunkViewerPage };
          },
        },
        {
          path: 'datasets/:datasetId/metadata',
          lazy: async () => {
            const { MetadataPage } = await import('@/features/datasets/MetadataPage');
            return { Component: MetadataPage };
          },
        },
        {
          path: 'datasets/:datasetId/artifacts',
          lazy: async () => {
            const { ArtifactsPage } = await import('@/features/datasets/ArtifactsPage');
            return { Component: ArtifactsPage };
          },
        },
        {
          path: 'compilation-templates',
          lazy: async () => {
            const { CompilationTemplatesPage } = await import('@/features/pipelines/CompilationTemplatesPage');
            return { Component: CompilationTemplatesPage };
          },
        },
        {
          path: 'files',
          lazy: async () => {
            const { FileBrowserPage } = await import('@/features/files/FileBrowserPage');
            return { Component: FileBrowserPage };
          },
        },
        {
          path: 'datasets/:datasetId/test',
          lazy: async () => {
            const { RetrievalTestPage } = await import('@/features/datasets/RetrievalTestPage');
            return { Component: RetrievalTestPage };
          },
        },
        {
          path: 'chat',
          lazy: async () => {
            const { AssistantListPage } = await import('@/features/chat/AssistantListPage');
            return { Component: AssistantListPage };
          },
        },
        {
          path: 'chat/:assistantId/compare',
          lazy: async () => {
            const { ComparisonPage } = await import('@/features/chat/ComparisonView');
            return { Component: ComparisonPage };
          },
        },
        {
          path: 'chat/:assistantId/settings',
          lazy: async () => {
            const { AssistantSettingsPanel } = await import('@/features/chat/AssistantSettingsPanel');
            return { Component: AssistantSettingsPanel };
          },
        },
        {
          path: 'chat/:assistantId/:conversationId?',
          lazy: async () => {
            const { ChatPage } = await import('@/features/chat/ChatPage');
            return { Component: ChatPage };
          },
        },
        {
          path: 'agents',
          lazy: async () => {
            await loadNamespaces('canvas', 'agents');
            const { AgentListPage } = await import('@/features/agents/AgentListPage');
            return { Component: AgentListPage };
          },
        },
        {
          path: 'search-apps',
          lazy: async () => {
            const { SearchAppListPage } = await import('@/features/search/SearchPages');
            return { Component: SearchAppListPage };
          },
        },
        {
          path: 'search-apps/:searchAppId',
          lazy: async () => {
            const { SearchPage } = await import('@/features/search/SearchPages');
            return { Component: SearchPage };
          },
        },
        {
          path: 'skill-spaces',
          lazy: async () => {
            const { SkillSpacesPage } = await import('@/features/agents/SkillSpacesPage');
            return { Component: SkillSpacesPage };
          },
        },
        {
          path: 'memories',
          lazy: async () => {
            await loadNamespaces('agents');
            const { MemoryListPage } = await import('@/features/agents/MemoryPages');
            return { Component: MemoryListPage };
          },
        },
        {
          path: 'memories/:memoryId',
          lazy: async () => {
            await loadNamespaces('agents');
            const { MemoryDetailPage } = await import('@/features/agents/MemoryPages');
            return { Component: MemoryDetailPage };
          },
        },
        {
          path: 'agents/templates',
          lazy: async () => {
            await loadNamespaces('canvas', 'agents');
            const { TemplateGalleryPage } = await import('@/features/agents/AgentListPage');
            return { Component: TemplateGalleryPage };
          },
        },
        {
          path: 'agents/:agentId',
          lazy: async () => {
            await loadNamespaces('canvas', 'agents');
            const { AgentEditorPage } = await import('@/features/agents/AgentEditorPage');
            return { Component: AgentEditorPage };
          },
        },
        {
          path: 'agents/:agentId/runs/:runId?',
          lazy: async () => {
            await loadNamespaces('canvas', 'agents');
            const { RunHistoryPage } = await import('@/features/agents/RunHistoryPage');
            return { Component: RunHistoryPage };
          },
        },
        {
          path: 'agents/:agentId/triggers',
          lazy: async () => {
            await loadNamespaces('canvas', 'agents');
            const { TriggersPage } = await import('@/features/agents/TriggersPage');
            return { Component: TriggersPage };
          },
        },
        {
          path: 'settings/mcp',
          lazy: async () => {
            await loadNamespaces('canvas', 'agents');
            const { McpServersPage } = await import('@/features/settings/ToolSettingsPages');
            return { Component: McpServersPage };
          },
        },
        {
          path: 'channels',
          lazy: async () => {
            const { ChannelListPage } = await import('@/features/channels/ChannelPages');
            return { Component: ChannelListPage };
          },
        },
        {
          path: 'channels/:channelId',
          lazy: async () => {
            const { ChannelDetailPage } = await import('@/features/channels/ChannelPages');
            return { Component: ChannelDetailPage };
          },
        },
        {
          path: 'data-sources',
          lazy: async () => {
            const { DataSourceCatalogPage } = await import('@/features/data-sources/DataSourcePages');
            return { Component: DataSourceCatalogPage };
          },
        },
        {
          path: 'data-sources/:dataSourceId',
          lazy: async () => {
            const { DataSourceDetailPage } = await import('@/features/data-sources/DataSourcePages');
            return { Component: DataSourceDetailPage };
          },
        },
        {
          path: 'settings/credentials',
          lazy: async () => {
            await loadNamespaces('canvas', 'agents');
            const { ToolCredentialsPage } = await import('@/features/settings/ToolSettingsPages');
            return { Component: ToolCredentialsPage };
          },
        },
        {
          path: 'pipelines/:pipelineId',
          lazy: async () => {
            await loadNamespaces('canvas', 'agents');
            const { PipelineEditorPage } = await import('@/features/pipelines/PipelineEditorPage');
            return { Component: PipelineEditorPage };
          },
        },
        ...(flags.administration
          ? adminPages.map(([path, page]) => ({
              path,
              loader: requirePlatformAdmin(queryClient),
              lazy: admin(page),
            }))
          : []),
        { path: '*', element: <RouteError notFound /> },
      ],
    },
  ];
}

export function createAppRouter(queryClient: QueryClient) {
  return createBrowserRouter(createRoutes(queryClient));
}
