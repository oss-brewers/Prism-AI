// Generated from openapi/v1.json by "npm run generate". Do not edit.

export interface paths {
    "/rag/v1/whoami": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["WhoAmI"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/api-keys": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListApiKeys"];
        put?: never;
        post: operations["CreateApiKey"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/api-keys/{keyId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["RevokeApiKey"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/grants": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["PutGrant"];
        post?: never;
        delete: operations["DeleteGrant"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/grants": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDatasetGrants"];
        put?: never;
        post: operations["GrantDataset"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/grants/{grantId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["RevokeDatasetGrant"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/memories/{memoryId}/grants": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListMemoryGrants"];
        put?: never;
        post: operations["GrantMemory"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/memories/{memoryId}/grants/{grantId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["RevokeMemoryGrant"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/system/info": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The version, the roles and the plugins of this host. */
        get: operations["GetSystemInfo"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/system/providers": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The health of the model provider instances whose circuit has changed state. */
        get: operations["GetProviderHealth"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetSystemStatus"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/plugins": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListPlugins"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/jobs/dead-letters": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDeadLetters"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/jobs/dead-letters/{deadLetterId}/redrive": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RedriveDeadLetter"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/jobs/dead-letters/{deadLetterId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["DiscardDeadLetter"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/secrets/rotate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RotateSecretKeys"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/operations/{operationId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetOperation"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/settings": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListSettings"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/settings/{name}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetSetting"];
        post?: never;
        delete: operations["ResetSetting"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/webhook-subscriptions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListWebhookSubscriptions"];
        put?: never;
        post: operations["CreateWebhookSubscription"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/webhook-subscriptions/{subscriptionId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetWebhookSubscription"];
        put: operations["UpdateWebhookSubscription"];
        post?: never;
        delete: operations["DeleteWebhookSubscription"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/webhook-subscriptions/{subscriptionId}/deliveries": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListWebhookDeliveries"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/webhook-subscriptions/{subscriptionId}/deliveries/{deliveryId}:redeliver": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RedeliverWebhook"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/tenants/{tenant}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetTenant"];
        put: operations["UpdateTenant"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/tenants/{tenant}:erase": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["EraseTenant"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/tenants/{tenant}/limits": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetTenantLimits"];
        put: operations["ReplaceTenantLimits"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/tenants/{tenant}/limits/{kind}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetTenantLimit"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/tenants/{tenant}/retention": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetTenantRetention"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/tenants/{tenant}/retention/{category}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetTenantRetention"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/tenants/{tenant}:export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ExportTenant"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/tenants/{tenant}/exports": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListTenantExports"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/tenants/{tenant}/exports/{exportId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetTenantExport"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/tenants/{tenant}/exports/{exportId}/download": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["DownloadTenantExport"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/deletion-check": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["CheckDeletion"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDatasets"];
        put?: never;
        post: operations["CreateDataset"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDataset"];
        put?: never;
        post?: never;
        delete: operations["DeleteDataset"];
        options?: never;
        head?: never;
        patch: operations["UpdateDataset"];
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/tag-source": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetTagSource"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/tags": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListTags"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/tags:rename": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RenameTag"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/tags:merge": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["MergeTags"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/tags/{tag}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["DeleteTag"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/stats": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDatasetStats"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDocuments"];
        put?: never;
        post: operations["UploadDocuments"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents:batch": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["BatchDocuments"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDocument"];
        put?: never;
        post?: never;
        delete: operations["DeleteDocument"];
        options?: never;
        head?: never;
        patch: operations["UpdateDocument"];
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}/chunks": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListChunks"];
        put?: never;
        post: operations["AddChunk"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}/chunks:batch": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["BatchChunks"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}/chunks/{chunkId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["DeleteChunk"];
        options?: never;
        head?: never;
        patch: operations["UpdateChunk"];
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/edits": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDatasetManualEdits"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}/edits": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetManualEdits"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}/parsed": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetParsedDocument"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/metadata": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMetadata"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch: operations["UpdateMetadata"];
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/metadata/fields": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["AddMetadataField"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/metadata/fields/{name}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["DeleteMetadataField"];
        options?: never;
        head?: never;
        patch: operations["UpdateMetadataField"];
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/embedding-model:check": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CheckEmbeddingModel"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/uploads": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CreateUpload"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/uploads/{uploadId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetUpload"];
        put?: never;
        post?: never;
        delete: operations["AbortUpload"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/uploads/{uploadId}/parts/{number}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["PutUploadPart"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/uploads/{uploadId}/complete": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CompleteUpload"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}/images/{imageId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDocumentImage"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}/thumbnail": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDocumentThumbnail"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/templates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The dataset's ingestion template pins, in the order they are tried. */
        get: operations["GetDatasetTemplates"];
        /** Pins the dataset's ingestion templates, and says how many documents' configuration that changes. */
        put: operations["SetDatasetTemplates"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}/content": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["DownloadDocument"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/documents/{documentId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDocumentById"];
        put?: never;
        post?: never;
        delete: operations["DeleteDocumentById"];
        options?: never;
        head?: never;
        patch: operations["UpdateDocumentById"];
        trace?: never;
    };
    "/rag/v1/catalog/parsers": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListParsers"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/catalog/parsing-modes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListParsingModes"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/uploads/quarantine": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListQuarantinedUploads"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/files": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListFiles"];
        put?: never;
        post: operations["UploadFiles"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/files/{fileId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetFile"];
        put?: never;
        post?: never;
        delete: operations["DeleteFile"];
        options?: never;
        head?: never;
        patch: operations["RenameFile"];
        trace?: never;
    };
    "/rag/v1/files/{fileId}/content": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["DownloadFile"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/files/{fileId}/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["PreviewFile"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/files:import": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ImportUrl"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/files:move": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["MoveFiles"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/files:delete": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["DeleteFiles"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/files:link": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["LinkFiles"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/folders": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CreateFolder"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/folders/{folderId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["DeleteFolder"];
        options?: never;
        head?: never;
        patch: operations["RenameFolder"];
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents:parse": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ParseDocuments"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents:reapply": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Ingests again the documents whose configuration changed since their last run; with dryRun, only counts them. */
        post: operations["ReapplyDocuments"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents:cancel": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CancelDocumentIngestion"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents:retry": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RetryDocumentIngestion"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/ingestion-runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDatasetIngestionRuns"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/events": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["StreamDatasetProgress"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/reembed": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ReembedDataset"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/search/migrate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["MigrateSearchIndex"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/search/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["VerifySearchIndex"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/search/rebuild": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RebuildSearchIndex"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/admin/storage/migrate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["MigrateBlobStore"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/ingestion-runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListIngestionRuns"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/ingestion-runs/{runId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetIngestionRun"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/retrieval": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["Retrieve"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/answers": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** A cited answer to a question, streamed as server-sent events or given whole; nothing of it is stored. */
        post: operations["Answer"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/citations:attribute": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Attributes a text's markers, and its uncited sentences by similarity, to passages named by handle or supplied as text. */
        post: operations["AttributeCitations"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/tools/grep-chunks": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** The chunks whose text matches a regular expression, in reading order. */
        post: operations["ToolGrepChunks"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/tools/search-keyword-chunks": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Up to five queries by keyword, merged by best relevance. */
        post: operations["ToolSearchKeywordChunks"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/tools/search-semantic-chunks": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Up to five queries by meaning, merged by best relevance. */
        post: operations["ToolSearchSemanticChunks"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/tools/read-chunks": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Named chunks of one document with their neighbours, in reading order. */
        post: operations["ToolReadChunks"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/tools/search-metadata": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** The documents whose metadata meets conditions. */
        post: operations["ToolSearchMetadata"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/tools/navigate-tree": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** The documents whose compiled structure matches a query, with a short outline. */
        post: operations["ToolNavigateTree"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/tools/navigate-structure": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** A document's outline and its claims that match a query. */
        post: operations["ToolNavigateStructure"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/tools/graph-neighbours": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** The entities a query names, with their relations and the source chunks of each. */
        post: operations["ToolGraphNeighbours"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/evaluation-sets": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListEvaluationSets"];
        put?: never;
        post: operations["CreateEvaluationSet"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/evaluation-sets/{setId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetEvaluationSet"];
        put: operations["ReplaceEvaluationSet"];
        post?: never;
        delete: operations["DeleteEvaluationSet"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/evaluation-sets/{setId}/runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListEvaluationRuns"];
        put?: never;
        post: operations["RunEvaluationSet"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/evaluation-sets/{setId}/runs/{runId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetEvaluationRun"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/evaluation-sets/{setId}/comparison": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["CompareEvaluationRuns"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/saved-queries": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListSavedQueries"];
        put?: never;
        post: operations["SaveQuery"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/saved-queries/{queryId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["DeleteSavedQuery"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/retrieval/comparison": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CompareRetrievalSettings"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/compilation-template-groups": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListCompilationTemplateGroups"];
        put?: never;
        post: operations["CreateCompilationTemplateGroup"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/compilation-template-groups/{groupId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetCompilationTemplateGroup"];
        put: operations["UpdateCompilationTemplateGroup"];
        post?: never;
        delete: operations["DeleteCompilationTemplateGroup"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/compilation-templates/builtins": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListBuiltinCompilationTemplates"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/compilation/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetCompilationStatus"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/artifacts:regenerate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RegenerateArtifacts"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/artifacts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListArtifacts"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/graph/entities": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The entities of the dataset's graph that a query names, as the caller may see them. */
        get: operations["ListGraphEntities"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/graph/neighbours": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The relations from and to the entity of the key, to a depth of 1 or 2, between entities the caller may see. */
        get: operations["ListGraphNeighbours"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/graph/communities": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The communities of the dataset's graph at a level, the most highly rated first, that rest only on documents the caller may read. */
        get: operations["ListGraphCommunities"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/graph/community": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** A community of the dataset's graph by its key, with its report, members, parent and children. */
        get: operations["GetGraphCommunity"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/artifacts/graph": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetArtifactGraph"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/artifacts/{artifactId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetArtifact"];
        put: operations["UpdateArtifact"];
        post?: never;
        delete: operations["DeleteArtifact"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/navigation": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetNavigation"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/navigation/{nodeId}/children": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetNavigationChildren"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/skills": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDatasetSkills"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}/structure": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDocumentStructure"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/documents/{documentId}/claims": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDocumentClaims"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/memories/users/{subject}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        /** Forgets an end user across every memory of the tenant: their messages and items, and their messages among other users' sources. The user themselves, or a tenant administrator. */
        delete: operations["ForgetMemoryUser"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/memories": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListMemories"];
        put?: never;
        post: operations["CreateMemory"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/memories/{memoryId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMemory"];
        put: operations["UpdateMemory"];
        post?: never;
        delete: operations["DeleteMemory"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/memories/{memoryId}/messages": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListMemoryMessages"];
        put?: never;
        post: operations["WriteMemoryMessages"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/memories/{memoryId}/items": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListMemoryItems"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/memories/{memoryId}/items/search": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["SearchMemoryItems"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/memories/{memoryId}/items/{itemId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["DeleteMemoryItem"];
        options?: never;
        head?: never;
        patch: operations["UpdateMemoryItem"];
        trace?: never;
    };
    "/rag/v1/memories/{memoryId}/items/{itemId}/forget": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ForgetMemoryItem"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/memories/{memoryId}/items/{itemId}/source": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMemoryItemSource"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Lists the tenant's templates and the built-in ones. */
        get: operations["ListTemplates"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates/{kind}/{name}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** A template with its draft and its versions. */
        get: operations["GetTemplate"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates/{kind}/builtin/{name}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** A built-in template and its versions. */
        get: operations["GetBuiltInTemplate"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates/{kind}/{name}/versions/{number}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** A published version, resolved, or as written with ?form=source. */
        get: operations["GetTemplateVersion"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates/{kind}/builtin/{name}/versions/{number}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** A version of a built-in template. */
        get: operations["GetBuiltInTemplateVersion"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates/{kind}/{name}/usage": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** What pins the template's versions. */
        get: operations["GetTemplateUsage"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates/{kind}/{name}/draft": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        /** Saves the draft, if it is still the one the change started from. */
        put: operations["SaveTemplateDraft"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates/{kind}/{name}:publish": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Publishes the draft as a new version, or returns the latest one when nothing changed. */
        post: operations["PublishTemplate"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates/{kind}/{name}:retire": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Retires a version: what pins it keeps it; nothing new may. */
        post: operations["RetireTemplateVersion"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates/{kind}/{name}:restore": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Restores a retired version. */
        post: operations["RestoreTemplateVersion"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates/{kind}/{name}:set-current": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Makes a version the one a reference without a version resolves to. */
        post: operations["SetCurrentTemplateVersion"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates:validate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Validates a document without saving it, and gives its findings, identity and resolved form. */
        post: operations["ValidateTemplate"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates:export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** An archive of templates with the tenant templates and skills they name, each pinned by identity. */
        post: operations["ExportTemplates"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates:import": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Imports an archive: its skills, then its templates; reports what was created, what existed by identity and what could not be resolved. */
        post: operations["ImportTemplates"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/templates:test": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Runs a template on a sample without touching a dataset, and gives each stage's status, counters, warnings and the results asked for. */
        post: operations["TestTemplate"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}:apply-profile": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Applies a RAG profile to a dataset: tenant templates for the parameters' values, and the dataset's ingestion pins; a dry run says what it would do. */
        post: operations["ApplyProfile"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/catalog/chunkers": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The loaded chunkers, with the schema of their options. */
        get: operations["ListChunkers"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/catalog/enrichers": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The loaded enrichers, with the schema of their options. */
        get: operations["ListEnrichers"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/catalog/compilers": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The loaded compilers, with the schema of their options. */
        get: operations["ListCompilers"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/catalog/templates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The template kinds with their JSON Schemas, and the built-in templates. */
        get: operations["ListTemplateKinds"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/catalog/functions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The supporting functions templates may name, with their schemas. */
        get: operations["ListFunctions"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/catalog/ontologies": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The ontologies templates may name: the built-in ones and the current version of each of the tenant's, with their types. */
        get: operations["ListOntologies"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/catalog/strategies": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The retrieval strategies templates and requests may name, with the schema of each one's section and what it needs. */
        get: operations["ListStrategies"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/catalog/profiles": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The built-in RAG profiles, with the schema of their parameters and whether this host can serve each. */
        get: operations["ListProfiles"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/catalog/capabilities": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The strategies, functions and host capabilities templates may name. */
        get: operations["ListCapabilities"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/skills": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Lists the tenant's skills and the built-in ones, by a full-text match of name and description. */
        get: operations["ListSkills"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/skills/{name}/versions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        /** Puts a version of a skill from its files; the same files give the same version. */
        put: operations["PutSkillVersion"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/skills/{name}/versions/{version}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** A skill version: its front matter, files and the tokens of its instructions. */
        get: operations["GetSkillVersion"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/skills/{name}/versions/{version}/files/{path}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** A file of a skill version. */
        get: operations["GetSkillFile"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/skills/{name}/versions/{version}/prompt": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The prompt a template would get from the skill within a token budget. */
        get: operations["GetSkillPrompt"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/skills/builtin/{name}/versions/{version}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** A skill version: its front matter, files and the tokens of its instructions. */
        get: operations["GetBuiltInSkillVersion"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/skills/builtin/{name}/versions/{version}/files/{path}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** A file of a skill version. */
        get: operations["GetBuiltInSkillFile"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/skills/builtin/{name}/versions/{version}/prompt": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** The prompt a template would get from the skill within a token budget. */
        get: operations["GetBuiltInSkillPrompt"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/connectors": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListConnectors"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDataSources"];
        put?: never;
        post: operations["CreateDataSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDataSource"];
        put: operations["UpdateDataSource"];
        post?: never;
        delete: operations["DeleteDataSource"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}:test": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["TestDataSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}:pause": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["PauseDataSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}:resume": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ResumeDataSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/oauth/start": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["StartDataSourceOAuth"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/links": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDataSourceLinks"];
        put?: never;
        post: operations["CreateDataSourceLink"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/links/{linkId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateDataSourceLink"];
        post?: never;
        delete: operations["DeleteDataSourceLink"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/links/{linkId}:sync": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["SyncDataSourceLink"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/links/{linkId}:resume": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ResumeDataSourceLink"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/links/{linkId}:rebuild": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RebuildDataSourceLink"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/links/{linkId}:sync-permissions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["SyncPermissionsDataSourceLink"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/links/{linkId}:prune": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["PruneDataSourceLink"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/links/{linkId}:confirm-prune": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ConfirmDataSourceLinkPrune"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/links/{linkId}/runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDataSourceLinkRuns"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources/{dataSourceId}/runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDataSourceRuns"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/data-sources:test": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["TestNewDataSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/datasets/{datasetId}/data-sources": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDatasetDataSources"];
        put?: never;
        post: operations["CreateDatasetDataSourceLink"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/rag/v1/oauth/callback/{connector}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["CompleteDataSourceOAuth"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
}
export type webhooks = Record<string, never>;
export interface components {
    schemas: {
        ActiveWorkStatus: {
            kind: string;
            state: string;
            /** Format: int64 */
            count: number | string;
        };
        /** @description A chunk added to a document by hand (FR-CHK-004). */
        AddChunkRequest: {
            /** @description Its text. */
            text: string;
            /** @description Its keywords. */
            keywords?: null | string[];
            /** @description Its questions. */
            questions?: null | string[];
            /** @description Its tags. */
            tags?: null | string[];
            /**
             * Format: int32
             * @description Its place in the document's reading order; after the last chunk when not given.
             */
            ordinal?: null | number | string;
        };
        /** @description A request of `POST /answers` (L10, section 4). */
        AnswerHttpRequest: {
            /** @description The question. */
            question: string;
            /** @description A retrieval template, whose `answer` section gives the answer's settings. */
            template?: null | string;
            /** @description The datasets to search; the template's when it names them. */
            datasets?: unknown[];
            /** @description The documents to restrict the search to. */
            documents?: null | unknown[];
            /** @description The conversation before the question, oldest first. */
            history?: null | components["schemas"]["RetrievalTurn"][];
            settings?: null | components["schemas"]["RetrievalSettings"];
            /** @description The strategy, without a template. */
            strategy?: null | string;
            answer?: null | components["schemas"]["AnswerOverrides"];
            /** @description Whether the answer is streamed as server-sent events; one response when false. */
            stream?: boolean;
        };
        /** @description The answer measures of a run, each the mean over the cases it applies to, from 0 to 1; null where no case applies (C5.9). */
        AnswerMeasures: {
            /**
             * Format: double
             * @description The share of an answer's sentences its supplied passages support.
             */
            groundedness: null | number | string;
            /**
             * Format: double
             * @description The share of citations whose cited passages support the sentence they mark.
             */
            citationPrecision: null | number | string;
            /**
             * Format: double
             * @description The share of an answer's sentences that carry a citation.
             */
            citationCoverage: null | number | string;
            /**
             * Format: double
             * @description For the cases with no answer to give, the share answered with the empty response or a refusal.
             */
            unanswerable: null | number | string;
            /**
             * Format: double
             * @description For the cases with expected statements, the share of them the answer states.
             */
            statements: null | number | string;
            /** @description The grader the measures came from: the model's reference, or `lexical`. */
            grader: string;
        };
        /** @description What a request may change of an answer's settings (L10, section 4); with a template, only to make it smaller. */
        AnswerOverrides: {
            /** @description The model target; without a template only. */
            model?: null | string;
            /** @description The instructions; without a template only. */
            instructions?: null | string;
            /**
             * Format: int32
             * @description The most tokens the answer may take; with a template, at most the template's.
             */
            maxOutputTokens?: null | number | string;
            /** @description How the answer carries its citations: `structured`, `inline` or `none`. */
            citations?: null | string;
            /** @description The answer when nothing is found. */
            emptyResponse?: null | string;
            /**
             * Format: int32
             * @description The turns of history given to the model; with a template, at most the template's.
             */
            historyTurns?: null | number | string;
        };
        /** @description The response of `POST /answers` with `stream: false`: the completed answer, with its usage beside it. */
        AnswerResponse: {
            /** @description The answer. */
            text: string;
            /** @description Its citations. */
            citations: {
                /**
                 * Format: int32
                 * @description The offset of its first character in the text without markers.
                 */
                start: number | string;
                /**
                 * Format: int32
                 * @description The offset after its last character.
                 */
                end: number | string;
                /** @description The numbers of its sources, in ascending order. */
                sources: (number | string)[];
            }[];
            /** @description Its sources. */
            sources: {
                /**
                 * Format: int32
                 * @description Its number.
                 */
                id: number | string;
                /** @description Where it comes from: `corpus` or the kind of a tool's result. */
                kind: string;
                /** @description The chunk. */
                chunkId: null | string;
                /** @description The chunk's document. */
                document: string;
                /** @description The document's name. */
                documentName: null | string;
                /** @description The chunk's dataset. */
                dataset: string;
                /** @description The pages. */
                pages: (number | string)[];
                /** @description Where on the pages (JSON). */
                positions: unknown;
                /**
                 * Format: double
                 * @description Its relevance when it was retrieved.
                 */
                score: null | number | string;
                /**
                 * Format: uri
                 * @description Where it came from.
                 */
                sourceUrl: null | string;
                /** @description The passage as the model was given it, which a reader sees beside the citation (FR-CHAT-007). */
                text: null | string;
                /** @description The passage's signed handle, for a passage retrieval gave. */
                ref?: null | string;
            }[];
            /** @description Whether a strategy finished its work, or stopped at a bound (L01, section 3.1). */
            completeness: {
                /** @description True when it stopped early. */
                partial: boolean;
                /** @description The bound it stopped at, such as `deadline`, `model-calls` or `rounds`; null when complete. */
                bound?: null | string;
            };
            /** @description Why the model stopped. */
            finishReason: string;
            /** @description The tokens the model read and wrote. */
            usage: {
                /**
                 * Format: int64
                 * @description Read.
                 */
                inputTokens: number | string;
                /**
                 * Format: int64
                 * @description Written.
                 */
                outputTokens: number | string;
                /**
                 * Format: int64
                 * @description The event's place in the answer, from 1.
                 */
                sequence: number | string;
            };
            /** @description The strategy that retrieved. */
            strategy?: string;
            /** @description The model's reasoning, when it gave any. */
            reasoning?: null | string;
            /** @description The sentences the answer check removed. */
            unsupported?: {
                /** @description The sentence. */
                text: string;
                /** @description Why: `unsupported` or `partly supported`. */
                reason: string;
            }[];
        };
        /** @description The tokens the model read and wrote. */
        AnswerUsage: {
            /**
             * Format: int64
             * @description Read.
             */
            inputTokens: number | string;
            /**
             * Format: int64
             * @description Written.
             */
            outputTokens: number | string;
            /**
             * Format: int64
             * @description The event's place in the answer, from 1.
             */
            sequence: number | string;
        };
        /** @description An API key, without its secret. */
        ApiKeyResponse: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /** @description Its name. */
            name: string;
            /** @description The part of the key that is shown, to tell keys apart. */
            prefix: string;
            /** @description What it may do. */
            scopes: string[];
            /** @description The resources it is limited to, as `kind:id`; null for every resource its scopes reach. */
            resourceScope: null | string[];
            /** @description The role it acts with in its tenant: its creator's when it was made. */
            role: string;
            /**
             * Format: date-time
             * @description When it expires, if it does.
             */
            expiresAt: null | string;
            /**
             * Format: date-time
             * @description When it was last used, to the minute.
             */
            lastUsedAt: null | string;
            /**
             * Format: date-time
             * @description When it was revoked, if it was.
             */
            revokedAt: null | string;
            /**
             * Format: date-time
             * @description When it was made.
             */
            createdAt: string;
            /** @description The tenant-wide permissions the key reaches, in the suite form. */
            permissions?: string[];
            /** @description The subject who made the key. */
            createdBy?: null | string;
        };
        /** @description A template a profile's application uses: the profile's own, or a tenant template that extends it with the parameters' values. */
        AppliedTemplate: {
            /** @description The template's kind. */
            kind: string;
            /** @description The reference the dataset or a request names it by. */
            reference: string;
            /** @description Whether the application published it (a dry run: would publish it). */
            created: boolean;
            /** @description The values the parameters set in it, by pointer; empty for the profile's own. */
            overrides: Record<string, never>;
        };
        /** @description A profile to apply to a dataset (L10, section 3.1; C5.10). */
        ApplyProfileRequest: {
            /** @description The profile's reference, such as `builtin/graph`. */
            profile: string;
            parameters?: null | components["schemas"]["JsonObject"];
            /**
             * @description Whether to say what would be done and do nothing.
             * @default false
             */
            dryRun: boolean;
        };
        /** @description An artifact with its content. */
        ArtifactDetailDto: {
            /** @description What a list shows of it. */
            artifact: components["schemas"]["ArtifactDto"];
            /** @description Its body: text, or JSON for a mind map or a blueprint. */
            body: string;
            /** @description Its further fields, such as a section's pages or an entity's type. */
            fields: {
                [key: string]: string;
            };
            /** @description The chunks it was made from. */
            sources: string[];
        };
        /** @description An artifact of a dataset as a list shows it (FR-KC-022). */
        ArtifactDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /** @description Its kind. */
            kind: string;
            /** @description Its key within the kind, which compiling again keeps. */
            key: string;
            /** @description Its title. */
            title: string;
            /** @description The document of a document-scope artifact. */
            document: string;
            /** @description Its summary, when it has one. */
            summary: null | string;
            /** @description True when a person edited it; compiling again keeps the edit until a regeneration. */
            manual: boolean;
            /**
             * Format: date-time
             * @description When it last changed.
             */
            updatedAt: string;
            /** @description Why: `changed`, `manual` for a regeneration, or `edited`. */
            updatedReason: null | string;
            /** @description The key of its parent in a tree, a page index, a wiki or the skills directory; null at the top. */
            parent: null | string;
        };
        /** @description A dataset's compiled graph (FR-KC-013). */
        ArtifactGraphDto: {
            /** @description Its entities. */
            nodes: components["schemas"]["GraphNodeDto"][];
            /** @description Its relations. */
            edges: components["schemas"]["GraphEdgeDto"][];
        };
        /** @description A request of `POST /citations:attribute` (L08, section 9). */
        AttributionRequest: {
            /** @description The text with its `[ID:n]` markers. */
            text: string;
            /** @description Its sources. */
            sources: components["schemas"]["AttributionSource"][];
            /** @description Whether a sentence left without a marker is attributed by similarity. */
            attribute?: boolean;
        };
        /** @description A source of `POST /citations:attribute`: a passage handle, or text the caller obtained elsewhere. */
        AttributionSource: {
            /**
             * Format: int32
             * @description The number the text cites it under.
             */
            id: number | string;
            /** @description A passage handle that retrieval gave. */
            ref?: null | string;
            /** @description Text in place of a handle, marked `supplied`. */
            text?: null | string;
        };
        /** @description Auto-tags (FR-ENR-003): up to Count tags of the tag set of a tag-source dataset for each chunk. */
        AutoTagSettings: {
            /** @description The tag-source dataset whose tagged chunks are the examples (FR-DS-010). */
            tagSource: string;
            /**
             * Format: int32
             * @description The most tags a chunk is given, 1 to 10.
             * @default 3
             */
            count: number | string;
        };
        /** @description A compiler the platform has, as the template editor offers it. */
        BuiltinTemplateDto: {
            /** @description The kind of artifact it makes. */
            kind: string;
            /** @description Its id. */
            compiler: string;
            /** @description Its name. */
            displayName: string;
            /** @description `document` or `dataset`. */
            scope: string;
            /** @description The JSON schema of its settings. */
            optionsSchema: unknown;
        };
        /** @description What a template may name in this deployment beyond plugins: strategies, functions, and the host's capabilities. */
        CapabilitiesCatalogue: {
            /** @description The registered strategies. */
            strategies: components["schemas"]["StrategyInfo"][];
            /** @description The supporting functions. */
            functions: components["schemas"]["FunctionCatalogueItem"][];
            /** @description What the host supplies. */
            host: components["schemas"]["HostCapabilities"];
        };
        /** @description How one case ranked in two runs. */
        CaseRankDelta: {
            /**
             * Format: int32
             * @description The case's place in the set, from 0.
             */
            case: number | string;
            /** @description Its question. */
            question: string;
            /**
             * Format: int32
             * @description The rank of its first relevant result in the first run; null when it found none.
             */
            baseRank: null | number | string;
            /**
             * Format: int32
             * @description The same in the other run.
             */
            otherRank: null | number | string;
            /**
             * Format: int32
             * @description How many places the first relevant result rose in the other run (positive is better); null when either run found none.
             */
            delta: null | number | string;
        };
        /** @description A chunk a batch could not change. */
        ChunkBatchFailure: {
            /** @description The chunk id given. */
            id: string;
            /** @description The error's code. */
            code: string;
            /** @description What went wrong. */
            message: string;
        };
        /** @description One action on several chunks of a document (FR-CHK-004, 005). */
        ChunkBatchRequest: {
            /** @description `enable`, `disable` or `delete`. */
            action: string;
            /** @description The chunks, at most 500. */
            chunkIds: string[];
        };
        /** @description What a batch of chunks did. */
        ChunkBatchResponse: {
            /**
             * Format: int32
             * @description The chunks it changed.
             */
            affected: number | string;
            /** @description The chunks it could not change, each with why. */
            failures: components["schemas"]["ChunkBatchFailure"][];
        };
        /** @description A chunker as the catalogue lists it. */
        ChunkerCatalogItem: {
            /** @description Its identifier, which a template's `stages.chunk.chunker` names. */
            id: string;
            /** @description Its name for people. */
            displayName: string;
            /** @description The JSON Schema of its options. */
            optionsSchema: unknown;
            /** @description The block types it reads; empty for all. */
            acceptedBlockTypes: string[];
        };
        /** @description How the chunker of the dataset's template splits a document (FR-CHUNK-001…005, FR-CHUNK-010). */
        ChunkerSettings: {
            /**
             * Format: int32
             * @description The recommended chunk size in tokens, 64 to 8,192.
             */
            chunkSize: number | string;
            /**
             * Format: int32
             * @description The share of a chunk that starts the next, 0 to 50.
             */
            overlapPercent: number | string;
            /** @description Where a text may be split, in order of preference. */
            delimiters: string[];
            /** @description Where each chunk is split again into child chunks for search (FR-CHUNK-005); none when not given. */
            childDelimiters?: null | string;
            /** @description The Table template's role of each column by name: `auto`, `indexing`, `metadata` or `both`. */
            columnRoles?: null | {
                [key: string]: string;
            };
        };
        /** @description How a passage was graded for a question (L08, section 5). */
        ChunkGrade: {
            /** @description `relevant`, `partial` or `irrelevant`. */
            grade: string;
            /**
             * Format: double
             * @description How well it helps, from 0 to 1.
             */
            score: number | string;
            /** @description The sentences of a partial passage that help, by index from 0. */
            sentences?: (number | string)[];
            /** @description True when no model graded it, and its retrieval relevance stands in for the score. */
            ungraded?: boolean;
        };
        /** @description Where a chunk is on a page (FR-CHK-002). */
        ChunkPosition: {
            /**
             * Format: int32
             * @description The page, counted from zero.
             */
            page: number | string;
            /** @description Its bounding box in page points from the top left corner: left, top, right and bottom. */
            box: (number | string)[];
        };
        /** @description How a chunk ranked with each of two settings. */
        ChunkRankChange: {
            /** @description The chunk. */
            chunk: string;
            /** @description Its text. */
            text: string;
            /** @description Its document's name. */
            documentName: string;
            /**
             * Format: int32
             * @description Its rank with the first settings, from 1; null when they did not return it.
             */
            firstRank: null | number | string;
            /**
             * Format: int32
             * @description The same with the second settings.
             */
            secondRank: null | number | string;
            /**
             * Format: int32
             * @description How many places it rose with the second settings (positive is better); null when one of them did not return it.
             */
            delta: null | number | string;
        };
        /** @description A chunk of a document's active generation, as its index record holds it. */
        ChunkView: {
            /** @description The chunk's id. */
            id: string;
            /**
             * Format: int32
             * @description Its place in the document's reading order.
             */
            ordinal: number | string;
            /** @description Its kind, as the index names it. */
            kind: string;
            /** @description Its text. */
            text: string;
            /**
             * Format: int32
             * @description Its tokens.
             */
            tokenCount: number | string;
            /** @description The pages it comes from. */
            pages: (number | string)[];
            /** @description The headings above it. */
            headingPath: string[];
            /** @description Whether retrieval uses it. */
            available: boolean;
            /** @description The image of a figure chunk, served at `…/documents/{document}/images/{imageId}` (FR-PARSE-031); null for other chunks. */
            imageId?: null | string;
            /** @description Its keywords, generated or given. */
            keywords?: null | string[];
            /** @description Its questions, generated or given. */
            questions?: null | string[];
            /** @description Its tags. */
            tags?: null | string[];
            /**
             * @description Whether it was added or changed by hand (FR-CHK-006).
             * @default false
             */
            manual: boolean;
            /** @description Where it is on its pages, which the chunk viewer highlights (FR-CHK-002); none for a format without positions. */
            positions?: null | components["schemas"]["ChunkPosition"][];
        };
        /** @description A span of an answer's text and the sources that support it. */
        CitationSpan: {
            /**
             * Format: int32
             * @description The offset of its first character in the text without markers.
             */
            start: number | string;
            /**
             * Format: int32
             * @description The offset after its last character.
             */
            end: number | string;
            /** @description The numbers of its sources, in ascending order. */
            sources: (number | string)[];
        };
        /** @description An answer with its citations as a structure beside its text, which carries no markers (design document 06, section 13). */
        CitedAnswer: {
            /** @description The answer without its markers. */
            text: string;
            /** @description The cited spans, in the order of the text. */
            citations: components["schemas"]["CitationSpan"][];
            /** @description The sources the spans cite, by number. */
            sources: components["schemas"]["SourceRef"][];
        };
        /** @description A claim of a document, with its quote and chunk. */
        ClaimDto: {
            /** @description The claim. */
            statement: string;
            /** @description The words it rests on. */
            quote: string;
            /** @description The chunk. */
            chunkId: string;
        };
        /** @description A finding of a community's report. */
        CommunityFinding: {
            /** @description The statement. */
            text: string;
            /** @description The keys of the entities it rests on. */
            entities: string[];
        };
        /** @description Where the compilation of one kind of artifact of a dataset stands (FR-KC-021). */
        CompilationKindStatus: {
            /** @description The kind of artifact. */
            kind: string;
            /** @description `idle`, `pending` (changes wait), `running` or `failed` (the last run failed and nothing waits). */
            state: string;
            /**
             * Format: int32
             * @description How many changes wait to be compiled.
             */
            backlog: number | string;
            /**
             * Format: date-time
             * @description When a run last succeeded.
             */
            lastSuccessAt: null | string;
            /** @description Why the last run failed, when it did. */
            lastError: null | string;
        };
        /** @description The compilation status of a dataset. */
        CompilationStatusDto: {
            /** @description The dataset. */
            dataset: string;
            /** @description Each kind of artifact compiled or waiting, by kind. */
            kinds: components["schemas"]["CompilationKindStatus"][];
        };
        /** @description A compiler as the catalogue lists it. */
        CompilerCatalogItem: {
            /** @description Its identifier. */
            id: string;
            /** @description Its name for people. */
            displayName: string;
            /** @description The JSON Schema of its options. */
            optionsSchema: unknown;
            /** @description What it makes. */
            artifactKind: string;
            /** @description `document` or `dataset`. */
            scope: string;
        };
        /** @description Whether a strategy finished its work, or stopped at a bound (L01, section 3.1). */
        Completeness: {
            /** @description True when it stopped early. */
            partial: boolean;
            /** @description The bound it stopped at, such as `deadline`, `model-calls` or `rounds`; null when complete. */
            bound?: null | string;
        };
        /** @description Completes an upload: its parts, in order, become the file. */
        CompleteUploadRequest: {
            /** @description The SHA-256 of the whole file, in hexadecimal, which the composed content must have. */
            sha256: string;
            /**
             * @description True to have the new document parsed at once (FR-ING-003).
             * @default false
             */
            autoParse: boolean;
        };
        /** @description A connector the workspace may use (FR-CON-001). */
        ConnectorDto: {
            /** @description Its id, which a data source names. */
            id: string;
            /** @description Its name. */
            displayName: string;
            /** @description How it signs in: `none`, `api_key`, `basic`, `oauth` or `service_account`. */
            authMethods: string[];
            /** @description What it does beyond a full listing: `incremental_cursor`, `deletion_detection`, `permissions`. */
            capabilities: string[];
            /** @description The JSON schema of its settings. */
            configSchema: unknown;
        };
        /** @description A key to make (L10, section 5): with permissions, or with the older scopes; one of the two. */
        CreateApiKeyRequest: {
            /** @description Its name, at most 100 characters. */
            name: string;
            /** @description The older form of what it may do: `datasets:read`, `datasets:write`, `agents:run` or `admin`. */
            scopes?: null | string[];
            /**
             * Format: date-time
             * @description When it expires; never when not given.
             */
            expiresAt?: null | string;
            /** @description The resources it is limited to, as `kind:id`. */
            resourceScope?: null | string[];
            /** @description What it may do, as tenant-wide permissions in either form (`rag.knowledge.read` or `knowledge.read_all`). */
            permissions?: null | string[];
            /** @description The datasets it is limited to. */
            datasetScope?: null | string[];
        };
        /** @description A key just made: the one time its secret is shown. */
        CreatedApiKeyResponse: {
            /** @description The key. */
            key: components["schemas"]["ApiKeyResponse"];
            /** @description The whole key, `prk_…`, which the caller sends as `Authorization: Bearer`. */
            secret: string;
            /** @description The whole key, as L10 names it; the same as string CreatedApiKeyResponse.Secret. */
            value?: string;
        };
        /** @description A new dataset; a field left out takes its default. */
        CreateDatasetRequest: {
            /** @description Its name, at most 128 characters. */
            name: string;
            /** @description What it holds. */
            description?: null | string;
            /** @description The primary language of its documents; `en` by default. */
            language?: null | string;
            /** @description `private` (the default) or `workspace`. */
            sharingScope?: null | string;
            /** @description Its embedding model; the workspace's default embedding model when not given. */
            embeddingModel?: null | string;
            /**
             * Format: int32
             * @description Its retrieval priority, 0 to 100; 0 by default.
             */
            priority?: null | number | string;
            /** @description Its built-in template; `general` by default. */
            template?: null | string;
            parser?: null | components["schemas"]["ParserSettings"];
            chunker?: null | components["schemas"]["ChunkerSettings"];
            indexer?: null | components["schemas"]["IndexerSettings"];
            enrichment?: null | components["schemas"]["EnrichmentSettings"];
        };
        /** @description A subscription just made, with the secret its deliveries are signed with, shown this once. */
        CreatedWebhookSubscriptionDto: {
            /** @description The subscription. */
            subscription: components["schemas"]["WebhookSubscriptionDto"];
            /** @description The signing secret. */
            secret: string;
        };
        /** @description A new folder. */
        CreateFolderRequest: {
            /** @description Its name. */
            name: string;
            /**
             * Format: uuid
             * @description The folder to make it in; the root when not given.
             */
            parentId?: null | string;
        };
        /** @description A resumable upload of one file to a dataset (design document 07, section 1.5). */
        CreateUploadRequest: {
            /** @description The file's name, which decides whether its type is allowed. */
            fileName: string;
            /**
             * Format: int64
             * @description The file's size, when known, checked against the largest file the deployment accepts.
             */
            size?: null | number | string;
        };
        /** @description A dataset as the API shows it. */
        DatasetDto: {
            /** @description Its id. */
            id: string;
            /** @description Its name, unique among its owner's datasets. */
            name: string;
            /** @description What it holds. */
            description: null | string;
            /** @description The primary language of its documents, such as `en`. */
            language: string;
            /** @description Who in the workspace sees it: `private` or `workspace`. */
            sharingScope: string;
            /** @description The user who created it. */
            ownerSubject: string;
            /** @description Its embedding model, `model@instance@provider`. */
            embeddingModel: string;
            /**
             * Format: int32
             * @description The dimensions of its vectors, captured when the model was chosen.
             */
            embeddingDimensions: number | string;
            /**
             * Format: int32
             * @description Its retrieval priority, 0 to 100 (FR-DS-005).
             */
            priority: number | string;
            /** @description How its documents are parsed and chunked. */
            parsingMode: components["schemas"]["ParsingMode"];
            /** @description Its counts. */
            stats: components["schemas"]["DatasetStats"];
            /**
             * Format: date-time
             * @description When it was created.
             */
            createdAt: string;
            /**
             * Format: date-time
             * @description When it last changed.
             */
            updatedAt: string;
            /** @description Whether it is a tag source, whose tagged chunks other datasets are tagged from (FR-DS-010). */
            isTagSource?: boolean;
        };
        /** @description A link made from a dataset's side: the data source, and the link's settings, the dataset being the route's. */
        DatasetLinkRequest: {
            /**
             * Format: uuid
             * @description The data source to link the dataset to.
             */
            dataSource: string;
            /** @description What of the source the link brings in, which the connector reads under `scope`. */
            scope?: unknown;
            /** @description How often it syncs: an interval such as `30m`, or a cron expression of five fields; every 30 minutes when not given. */
            schedule?: null | string;
            /** @description The time zone of a cron schedule; UTC when not given. */
            timeZone?: null | string;
            /** @description How often it prunes; daily when not given. */
            pruneSchedule?: null | string;
            /** @description Whether the documents it brings in are parsed at once; true when not given. */
            autoParse?: null | boolean;
            /** @description Whether a prune may remove more than 30 % of its items without confirmation. */
            allowLargeDeletions?: null | boolean;
        };
        /** @description A dataset's counts (FR-DS-008). */
        DatasetStats: {
            /**
             * Format: int64
             * @description The documents in it.
             */
            documents: number | string;
            /**
             * Format: int64
             * @description The chunks of their active generations.
             */
            chunks: number | string;
            /**
             * Format: int64
             * @description The tokens of those chunks.
             */
            tokens: number | string;
            /**
             * Format: int64
             * @description The size of the documents' files.
             */
            bytes: number | string;
        };
        /** @description A pin of a dataset. */
        DatasetTemplatePinDto: {
            /**
             * Format: int32
             * @description Its place, from 0.
             */
            position: number | string;
            /** @description The template's name. */
            name: string;
            /**
             * Format: int32
             * @description The version's number.
             */
            version: number | string;
            /** @description The version's identity, `sha256:…`. */
            identity: string;
            /** @description The template's `match`, or null for the pin that takes every document. */
            match: unknown;
        };
        /** @description A dataset's pins, and how many of its documents' configuration a change of them changes. */
        DatasetTemplatesResponse: {
            /** @description The pins, in order; empty when the dataset ingests with its parsing mode. */
            pins: components["schemas"]["DatasetTemplatePinDto"][];
            /**
             * Format: int32
             * @description How many documents' effective configuration the change made differs; 0 when only read.
             */
            affectedDocuments: number | string;
        };
        /** @description What a data source signs in with; kept in the secret store and never shown. */
        DataSourceCredentialRequest: {
            /** @description `api_key`, `basic` or `service_account`; OAuth signs in through its own flow. */
            method: string;
            /** @description The API key or token, or a service account's key. */
            secret?: null | string;
            /** @description The user name, for basic sign-in. */
            username?: null | string;
            /** @description The password, for basic sign-in. */
            password?: null | string;
        };
        /** @description A data source of the workspace; its secrets are never shown. */
        DataSourceDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /** @description Its name. */
            name: string;
            /** @description Its connector. */
            connectorId: string;
            /** @description The connector's settings. */
            settings: unknown;
            /** @description `active`, `paused` or `needs_authorization`. */
            status: string;
            /** @description How it signs in; null without a credential. */
            authMethod: null | string;
            /** @description Whether a credential is kept. */
            hasCredential: boolean;
            /**
             * Format: date-time
             * @description When it was created.
             */
            createdAt: string;
            /**
             * Format: date-time
             * @description When it last changed.
             */
            updatedAt: string;
            /** @description The account the credential belongs to, when the source says. */
            account?: null | string;
            /**
             * Format: date-time
             * @description When an OAuth access token stops working; it is renewed before then.
             */
            credentialExpiresAt?: null | string;
        };
        /** @description A data source to create, or its settings to replace (FR-CON-002). */
        DataSourceRequest: {
            /** @description Its name, 1 to 128 characters. */
            name: string;
            /** @description Its connector. */
            connectorId: string;
            /** @description The connector's settings, as its schema describes them; an empty object when left out. */
            settings?: unknown;
            credential?: null | components["schemas"]["DataSourceCredentialRequest"];
        };
        /** @description What a test of a data source found (FR-CON-004). */
        DataSourceTestResponse: {
            /** @description Whether the settings are valid and the source answered with them. */
            valid: boolean;
            /** @description What is wrong, specifically; none when valid. */
            problems: string[];
        };
        DeadLetterPage: {
            supported: boolean;
            items: components["schemas"]["DeadLetterResponse"][];
            nextCursor: null | string;
        };
        DeadLetterResponse: {
            id: string;
            queue: string;
            jobType: string;
            jobId: string;
            workspace: null | string;
            /** Format: int32 */
            attempts: number | string;
            error: string;
            payloadSummary: string;
            /** Format: date-time */
            enqueuedAt: string;
            /** Format: date-time */
            deadAt: string;
            payloadUnreadable: boolean;
        };
        /** @description Files and folders to delete (FR-FILE-005, 006): a folder with everything in it, a file with its documents. */
        DeleteItemsRequest: {
            /** @description The files. */
            fileIds?: null | string[];
            /** @description The folders. */
            folderIds?: null | string[];
        };
        /** @description Derived data of a deleted thing that is still there. */
        DeletionRemnant: {
            /** @description Where: `database`, `index`, `blobs`, `secrets` or a module's own store. */
            store: string;
            /** @description What holds it: a table and column, a collection, a prefix. */
            location: string;
            /**
             * Format: int64
             * @description How many items.
             */
            count: number | string;
        };
        /** @description The report of a deletion check. */
        DeletionReportResponse: {
            /** @description `document`, `dataset` or `tenant`. */
            kind: string;
            /** @description What was checked. */
            id: string;
            /** @description Its tenant. */
            tenant: components["schemas"]["TenantId"];
            /** @description True when nothing remains. */
            complete: boolean;
            /** @description What remains. */
            remnants: components["schemas"]["DeletionRemnant"][];
            /** @description The stores looked in. */
            checked: string[];
            /**
             * Format: date-time
             * @description When.
             */
            checkedAt: string;
        };
        DependencyStatus: {
            name: string;
            provider: null | string;
            state: string;
            description: null | string;
            /** Format: double */
            durationMilliseconds: number | string;
        };
        /** @description The access list of a document from its source's permission metadata (FR-CON-011), as the API shows it. */
        DocumentAccessDto: {
            /** @description The source's principals, such as `user:ada@example.org` or `group:engineering`. */
            source: string[];
            /**
             * Format: int32
             * @description How many users and groups of the platform they map to.
             */
            principals: number | string;
            /**
             * Format: int32
             * @description How many of them map to no one of the platform.
             */
            unmapped: number | string;
        };
        /** @description What the results of one document add up to. */
        DocumentAggregate: {
            /** @description The document. */
            document: string;
            /** @description Its name. */
            name: string;
            /** @description Its dataset. */
            dataset: string;
            /**
             * Format: int32
             * @description How many of the ranked results are its chunks.
             */
            hits: number | string;
            /**
             * Format: double
             * @description The highest relevance among them.
             */
            bestScore: number | string;
        };
        /** @description One action on several documents of a dataset. */
        DocumentBatchRequest: {
            /** @description `enable`, `disable` or `delete`. */
            action: string;
            /** @description The documents, at most 500. */
            documentIds: unknown[];
        };
        /** @description What a batch did. */
        DocumentBatchResponse: {
            /**
             * Format: int32
             * @description The documents it changed.
             */
            affected: number | string;
            /** @description The ids it was given that name no document of the dataset. */
            notFound: unknown[];
        };
        /** @description A document as the API shows it. */
        DocumentDto: {
            /** @description Its id. */
            id: string;
            /** @description Its dataset. */
            datasetId: string;
            /** @description Its name. */
            name: string;
            /** @description Its media type, as its content shows it. */
            mediaType: string;
            /**
             * Format: int64
             * @description Its size.
             */
            sizeBytes: number | string;
            /** @description `pending`, `queued`, `running`, `succeeded`, `failed` or `cancelled`. */
            status: string;
            /** @description Whether retrieval uses it. */
            enabled: boolean;
            /**
             * Format: int32
             * @description The generation of its index records that retrieval reads; 0 before the first ingestion.
             */
            activeGeneration: number | string;
            /** @description Its counts. */
            stats: components["schemas"]["DocumentStats"];
            /** @description The user who uploaded it. */
            uploadedBy: string;
            /**
             * Format: date-time
             * @description When it was uploaded.
             */
            createdAt: string;
            /**
             * Format: date-time
             * @description When it last changed.
             */
            updatedAt: string;
            overrides?: null | components["schemas"]["ParserSettings"];
            /** @description Its metadata by field (FR-DS-011), which every chunk of its active generation carries; none when it has none. */
            metadata?: null | Record<string, never>;
            access?: null | components["schemas"]["DocumentAccessDto"];
        };
        /** @description A document whose metadata matched. */
        DocumentMatch: {
            /** @description The document. */
            document: string;
            /** @description Its name. */
            name: string;
            /**
             * Format: int32
             * @description How many of its chunks matched.
             */
            chunks: number | string;
        };
        /** @description A document's counts. */
        DocumentStats: {
            /**
             * Format: int32
             * @description Its pages, where it has pages.
             */
            pages: number | string;
            /**
             * Format: int32
             * @description The chunks of its active generation.
             */
            chunks: number | string;
            /**
             * Format: int64
             * @description Their tokens.
             */
            tokens: number | string;
        };
        /** @description A document's compiled outline (FR-KC-011). */
        DocumentStructureDto: {
            /** @description The document. */
            document: string;
            /** @description Its sections, in reading order. */
            sections: components["schemas"]["StructureSectionDto"][];
        };
        /** @description A saved draft and what was found in it. */
        DraftResponse: {
            /** @description The template's name. */
            name: string;
            /** @description Its kind. */
            kind: string;
            /** @description The saved draft's hash. */
            draftHash: string;
            /**
             * Format: date-time
             * @description When it was saved.
             */
            updatedAt: string;
            /** @description What the draft-stage validation found. */
            findings: components["schemas"]["TemplateFinding"][];
        };
        /**
         * @description Whether a dataset may change to an embedding model (FR-DS-003): free while it has no chunks; otherwise the model must
         *     give vectors of the same width, whose mean cosine similarity with the stored vectors of a sample of chunks is at least 0.90.
         */
        EmbeddingCompatibility: {
            /** @description Whether the change is allowed. */
            compatible: boolean;
            /** @description The model checked. */
            model: string;
            /**
             * Format: int32
             * @description The chunks embedded again.
             */
            sampled: number | string;
            /**
             * Format: int32
             * @description The width of the dataset's vectors.
             */
            dimensions: number | string;
            /**
             * Format: int32
             * @description The width of the model's vectors.
             */
            candidateDimensions: number | string;
            /**
             * Format: double
             * @description The mean cosine similarity of the sample; none when nothing was embedded.
             */
            meanSimilarity: null | number | string;
            /** @description Why the change is refused, or why it is free. */
            reason: string;
        };
        /** @description A model to check against the dataset's vectors (FR-DS-003). */
        EmbeddingModelCheckRequest: {
            /** @description The embedding model, as `model@instance@provider`. */
            model: string;
        };
        /** @description An enricher as the catalogue lists it. */
        EnricherCatalogItem: {
            /** @description Its identifier. */
            id: string;
            /** @description Its name for people. */
            displayName: string;
            /** @description The JSON Schema of its options. */
            optionsSchema: unknown;
            /** @description The chunk fields it writes. */
            producesFields: string[];
            /** @description What its model must be able to do. */
            requiredCapabilities: string;
        };
        /**
         * @description How a dataset's chunks are enriched by a model before they are indexed (FR-ENR-001, 002, 004…007, FR-DS-012; design
         *     document 05, section 9). Every enrichment is off until it is set.
         */
        EnrichmentSettings: {
            /**
             * Format: int32
             * @description The keywords of each chunk, 0 to 30; none when 0.
             * @default 0
             */
            keywords: number | string;
            /**
             * Format: int32
             * @description The questions each chunk answers, 0 to 10; none when 0.
             * @default 0
             */
            questions: number | string;
            /**
             * @description Whether each chunk is given a contextual summary.
             * @default false
             */
            summary: boolean;
            /** @description The document metadata the model fills in; none when not given. */
            metadataFields?: null | components["schemas"]["MetadataFieldDefinition"][];
            /** @description The built-in metadata filled without a model: `file_name`, `update_time`. */
            builtInMetadata?: null | string[];
            /** @description The dataset's own prompts, by enricher: `keywords`, `questions`, `summary`, `documentSummary`, `metadata`, `tags`. */
            prompts?: null | {
                [key: string]: string;
            };
            /** @description The chat model (`model@instance@provider`); the workspace's default chat model when not given. */
            model?: null | string;
            /**
             * @description Whether a failed enrichment fails the document's run, instead of a warning.
             * @default false
             */
            required: boolean;
            autoTags?: null | components["schemas"]["AutoTagSettings"];
        };
        /** @description A question of an evaluation set with what retrieval should find for it (FR-RET-022). */
        EvaluationCase: {
            /** @description The question. */
            question: string;
            /** @description The documents a relevant result comes from. */
            documents?: null | unknown[];
            /** @description The passages a relevant result holds: a result matches one when it holds at least half of its words. */
            passages?: null | string[];
            /** @description The expected answer, for the answer measures (C5.9); an empty one marks a question the datasets cannot answer. */
            answer?: null | string;
            /** @description Statements a good answer makes, for the answer measures (C5.9). */
            statements?: null | string[];
        };
        /** @description What a run found for one case. */
        EvaluationCaseResult: {
            /**
             * Format: int32
             * @description The case's place in the set, from 0.
             */
            case: number | string;
            /** @description Its question. */
            question: string;
            /**
             * Format: int32
             * @description The rank of the first relevant result, from 1; null when none of the first results is.
             */
            rank: null | number | string;
            /**
             * Format: double
             * @description Its recall at the run's depth.
             */
            recall: number | string;
            /**
             * Format: double
             * @description The reciprocal of Rank; 0 without one.
             */
            reciprocalRank: number | string;
            /**
             * Format: double
             * @description Its normalised discounted cumulative gain.
             */
            ndcg: number | string;
            /** @description The chunks of the first results, best first. */
            results: string[];
            /** @description The case's answer, when the run answered (C5.9). */
            answer?: null | string;
            measures?: null | components["schemas"]["AnswerMeasures"];
            /**
             * Format: int64
             * @description The tokens the case's answer reported (C5.9).
             */
            tokens?: null | number | string;
        };
        /** @description Two runs of a set side by side, with each case's rank delta. */
        EvaluationComparisonDto: {
            /** Format: uuid */
            base: string;
            /** Format: uuid */
            other: string;
            baseMetrics: components["schemas"]["EvaluationMetrics"];
            otherMetrics: components["schemas"]["EvaluationMetrics"];
            cases: components["schemas"]["CaseRankDelta"][];
        };
        /** @description What a run cost (C5.9). */
        EvaluationCost: {
            /**
             * Format: int32
             * @description The cases run.
             */
            cases: number | string;
            /**
             * Format: int64
             * @description The tokens the answers' model calls reported, input and output.
             */
            answerTokens: number | string;
            /**
             * Format: int64
             * @description The tokens the grader's calls reported.
             */
            graderTokens: number | string;
            /**
             * Format: int64
             * @description How long the run took.
             */
            milliseconds: number | string;
        };
        /** @description The metrics of a run, the mean over its cases. */
        EvaluationMetrics: {
            /**
             * Format: int32
             * @description The depth they are taken at.
             */
            k: number | string;
            /**
             * Format: double
             * @description Recall at K: the share of what was expected that the first results hold.
             */
            recall: number | string;
            /**
             * Format: double
             * @description The mean reciprocal rank of the first relevant result.
             */
            mrr: number | string;
            /**
             * Format: double
             * @description The normalised discounted cumulative gain at K.
             */
            ndcg: number | string;
        };
        /** @description A run of an evaluation set: its settings, metrics and cases; runs are kept as the set's history. */
        EvaluationRunDto: {
            /** Format: uuid */
            id: string;
            /** Format: uuid */
            set: string;
            settings: components["schemas"]["RetrievalSettings"];
            metrics: components["schemas"]["EvaluationMetrics"];
            cases: components["schemas"]["EvaluationCaseResult"][];
            /** Format: date-time */
            ranAt: string;
            /** @description The strategy the run retrieved with (C5.9). */
            strategy?: string;
            /** @description The retrieval template the run named, if any (C5.9). */
            template?: null | string;
            answers?: null | components["schemas"]["AnswerMeasures"];
            cost?: null | components["schemas"]["EvaluationCost"];
        };
        /** @description A run of an evaluation set. */
        EvaluationRunRequest: {
            settings?: null | components["schemas"]["RetrievalSettings"];
            /**
             * Format: int32
             * @description The depth the metrics are taken at, 1 to 50; 10 when left out.
             */
            k?: null | number | string;
            /** @description The retrieval template the cases are retrieved and answered under (C5.9), whose strategy the run uses unless string? EvaluationRunRequest.Strategy is given. */
            template?: null | string;
            /** @description The strategy the cases are retrieved with (C5.9); the template's, or `hybrid`, when none. */
            strategy?: null | string;
            /** @description Whether each case is also answered, and the answer measured (C5.9). */
            answers?: boolean;
        };
        /** @description An evaluation set of a dataset. */
        EvaluationSetDto: {
            /** Format: uuid */
            id: string;
            /** @description The identifier of a dataset. Its text form is `ds_` followed by 32 lower-case hexadecimal digits. */
            dataset: string;
            name: string;
            cases: components["schemas"]["EvaluationCase"][];
            /** Format: int32 */
            runs: number | string;
            /** Format: date-time */
            createdAt: string;
            /** Format: date-time */
            updatedAt: string;
        };
        /** @description An evaluation set to create or replace. */
        EvaluationSetRequest: {
            /** @description Its name, 1 to 200 characters. */
            name: string;
            /** @description Its questions, 1 to 200, each with at least one expected document or passage. */
            cases: components["schemas"]["EvaluationCase"][];
        };
        /** @description A template to export: a version, or the current one when none is named. */
        ExportTemplateItem: {
            /** @description Its kind. */
            kind: string;
            /** @description Its name. */
            name: string;
            /**
             * Format: int32
             * @description The version's number.
             */
            version?: null | number | string;
        };
        /** @description What to export (`POST /templates:export`): templates, with the tenant templates and skills they name. */
        ExportTemplatesRequest: {
            /** @description The templates. */
            templates: components["schemas"]["ExportTemplateItem"][];
        };
        /** @description A file of the workspace's file manager (FR-FILE-001). */
        FileDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /** @description Its name. */
            name: string;
            /**
             * Format: uuid
             * @description The folder it is in; none at the root.
             */
            folderId: null | string;
            /**
             * Format: int64
             * @description Its size.
             */
            sizeBytes: number | string;
            /** @description Its media type, as its content shows it. */
            mediaType: string;
            /** @description `upload` or `url`. */
            source: string;
            /**
             * Format: uri
             * @description The URL it was imported from.
             */
            sourceUrl: null | string;
            /** @description The documents it is linked to. */
            links: components["schemas"]["FileLink"][];
            /**
             * Format: date-time
             * @description When it was stored.
             */
            createdAt: string;
            /**
             * Format: date-time
             * @description When it last changed.
             */
            updatedAt: string;
        };
        /** @description A document a file is linked to (FR-FILE-003). */
        FileLink: {
            /** @description Its dataset. */
            datasetId: string;
            /** @description The document. */
            documentId: string;
        };
        /**
         * @description How much a finding matters; `error`, `warning` or `info` on the wire.
         * @enum {unknown}
         */
        FindingSeverity: "error" | "warning" | "info";
        /** @description A folder's contents, or the items whose names hold a search (FR-FILE-005). */
        FolderContents: {
            folder: null | components["schemas"]["FolderDto"];
            /** @description The folders from the root down to it. */
            breadcrumbs: components["schemas"]["FolderDto"][];
            /** @description The folders in it, by name. */
            folders: components["schemas"]["FolderDto"][];
            /** @description The files in it, by name. */
            files: components["schemas"]["FileDto"][];
        };
        /** @description A folder of the workspace's file manager (FR-FILE-001). */
        FolderDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /** @description Its name. */
            name: string;
            /**
             * Format: uuid
             * @description The folder it is in; none at the root.
             */
            parentId: null | string;
            /**
             * Format: date-time
             * @description When it was made.
             */
            createdAt: string;
        };
        /** @description A supporting function as the catalogue lists it (GET /catalog/functions). */
        FunctionCatalogueItem: {
            /** @description Its identifier, such as `dates.normalise`. */
            id: string;
            /**
             * Format: int32
             * @description Its version; a reference names it, as `id@version`.
             */
            version: number | string;
            /** @description What it does. */
            summary: string;
            /** @description The JSON Schema of its input. */
            inputSchema: unknown;
            /** @description The JSON Schema of its output. */
            outputSchema: unknown;
            /** @description Whether a model may call it as a tool. */
            callable: boolean;
            /** @description Whether it reads the tenant's reference data. */
            readsReferenceData: boolean;
            /** @description `constant`, `linear` or `heavy`. */
            cost: string;
        };
        /** @description The body of `PUT /grants` (L10, section 5): a role on a resource for a principal; granting again changes the role. */
        GrantRequest: {
            /** @description The resource. */
            resource: components["schemas"]["GrantResource"];
            /** @description `user:&lt;subject&gt;` or `group:&lt;group&gt;`, as the identity provider's tokens name them. */
            principal: string;
            /** @description `reader`, `editor` or `owner`. */
            role: string;
        };
        /** @description A resource that takes grants, by its kind and id. */
        GrantResource: {
            /** @description `dataset` or `memory`. */
            kind: string;
            /** @description The resource's id. */
            id: string;
        };
        /** @description A community of a dataset's graph: entities found together, with its report (L07, section 3.4; C5.6). */
        GraphCommunity: {
            /** @description Its dataset. */
            dataset: string;
            /** @description Its key, `community/&lt;level&gt;/&lt;hash&gt;`. */
            key: string;
            /**
             * Format: int32
             * @description Its level, 0 the finest.
             */
            level: number | string;
            /** @description Its report's title. */
            title: string;
            /** @description Its report's summary. */
            summary: string;
            /**
             * Format: double
             * @description How much it matters to the whole collection, from 0 to 10.
             */
            rating: number | string;
            /** @description Its report's findings, each with the keys of the entities it rests on. */
            findings?: components["schemas"]["CommunityFinding"][];
            /** @description The keys of the entities it holds. */
            members?: string[];
            /** @description The keys of the communities of the level below that it joins. */
            children?: string[];
            /** @description The key of the community of the level above that joins it, if any. */
            parent?: null | string;
            /** @description The documents it rests on. */
            sourceDocuments?: unknown[];
            /** @description Whether its report is the fallback written without a model, which a later run replaces. */
            fallback?: boolean;
        };
        /** @description The part of a dataset's graph a retrieval used (L01, section 4.1). */
        GraphContext: {
            /** @description The entities, rebuilt for the caller. */
            entities: components["schemas"]["GraphEntity"][];
            /** @description The relations whose sources were read. */
            relations: components["schemas"]["GraphRelation"][];
        };
        /** @description A relation between two entities of a dataset's graph. */
        GraphEdgeDto: {
            /**
             * Format: uuid
             * @description The entity it goes from.
             */
            from: string;
            /**
             * Format: uuid
             * @description The entity it goes to.
             */
            to: string;
            /** @description What it is. */
            relation: string;
            /**
             * Format: double
             * @description How often it was found.
             */
            weight: number | string;
        };
        /** @description An entity of a dataset's graph as the caller may see it (L07, section 6; C5.4). */
        GraphEntity: {
            /** @description Its dataset. */
            dataset: string;
            /** @description Its key. */
            key: string;
            /** @description Its canonical name. */
            name: string;
            /** @description Its type. */
            type: string;
            /** @description What the documents the caller may read say of it. */
            description: string;
            /** @description The other names it was found under. */
            aliases?: string[];
            /** @description The documents it rests on that the caller may read. */
            sourceDocuments?: unknown[];
            /** @description Its source chunks in those documents. */
            sourceChunkIds?: string[];
        };
        /** @description An entity of a dataset's graph. */
        GraphNodeDto: {
            /**
             * Format: uuid
             * @description The artifact's id.
             */
            id: string;
            /** @description Its name. */
            name: string;
            /** @description Its type. */
            type: string;
            /** @description What the documents say of it. */
            description: string;
            /**
             * Format: int32
             * @description How many chunks mention it.
             */
            sources: number | string;
        };
        /** @description A relation of a dataset's graph between two entities the caller may see (C5.4). */
        GraphRelation: {
            /** @description The key of the entity it starts at. */
            from: string;
            /** @description The key of the entity it ends at. */
            to: string;
            /** @description Its type. */
            relation: string;
            /**
             * Format: double
             * @description How often the documents state it.
             */
            weight: number | string;
            /**
             * Format: int32
             * @description How many steps from the entity asked for, 1 or 2.
             */
            depth: number | string;
            /** @description The name of the entity it starts at. */
            fromName?: string;
            /** @description The name of the entity it ends at. */
            toName?: string;
            /** @description Its source chunks the caller may read. */
            sourceChunkIds?: string[];
        };
        /** @description A request of `tools/graph-neighbours`. */
        GraphToolRequest: {
            /** @description The datasets searched. */
            datasets: unknown[];
            /** @description The entity's name, or words its description holds. */
            entity: null | string;
            /**
             * Format: int32
             * @description 1 or 2.
             * @default 1
             */
            depth: number | string;
        };
        /** @description A request of `tools/grep-chunks` (L10, section 5; C5.7). */
        GrepToolRequest: {
            /** @description The datasets searched. */
            datasets: unknown[];
            /** @description The regular expression. */
            pattern: null | string;
            /** @description Only these documents of the datasets. */
            documents?: null | unknown[];
        };
        /** @description What the host supplies that some templates need (L04, section 5, TPL-405 and TPL-633). */
        HostCapabilities: {
            /** @description Whether a skill script runner is supplied. */
            skillScripts: boolean;
            /** @description Whether an agentic retriever is supplied. */
            agenticRetriever: boolean;
            /** @description Whether a web search provider is loaded. */
            webSearch: boolean;
        };
        HostStatus: {
            hostId: string;
            kind: string;
            roles: string[];
            version: string;
            /** Format: date-time */
            startedAt: string;
            /** Format: date-time */
            lastSeenAt: string;
            state: string;
            queues: {
                [key: string]: number | string;
            };
        };
        /** @description What importing one template or skill of an archive did. */
        ImportEntry: {
            /** @description The template's or skill's name. */
            name: string;
            /** @description `created`, `existed` (a version with its identity was there) or `unresolved`. */
            outcome: string;
            /** @description The template's kind; null for a skill. */
            kind?: null | string;
            /** @description The template version's number, or the skill version's hash. */
            version?: null | string;
            /** @description The identity, `sha256:…`. */
            identity?: null | string;
            /** @description Why it could not be imported, or what differs. */
            message?: null | string;
        };
        /** @description What importing an archive did (`POST /templates:import`). */
        ImportReport: {
            /** @description The skills, in the archive's order. */
            skills: components["schemas"]["ImportEntry"][];
            /** @description The templates, dependencies first. */
            templates: components["schemas"]["ImportEntry"][];
        };
        /** @description A URL to import as a file (FR-ING-001), and the datasets to link it to. */
        ImportUrlRequest: {
            /**
             * Format: uri
             * @description The http or https URL.
             */
            url: string;
            /**
             * Format: uuid
             * @description The folder to keep the file in; the root when not given.
             */
            folderId?: null | string;
            /** @description The datasets to make a document of it in. */
            datasetIds?: null | unknown[];
            /**
             * @description Whether those documents are parsed at once.
             * @default false
             */
            autoParse: boolean;
        };
        /** @description What an import made. */
        ImportUrlResponse: {
            /** @description The file. */
            file: components["schemas"]["FileDto"];
            /** @description The documents linked to it. */
            documents: components["schemas"]["DocumentDto"][];
        };
        /** @description How the chunks are embedded and indexed (FR-IDX-002, design document 05, section 11). */
        IndexerSettings: {
            /**
             * Format: double
             * @description The weight of the document's name in the blended vector, 0 to 1.
             */
            filenameWeight: number | string;
            /** @description What is embedded: `text` (the processed text), `questions`, `summary`. */
            embeddedFields: string[];
        };
        /** @description How many documents a cancel reached. */
        IngestionCancelResponse: {
            /**
             * Format: int32
             * @description The runs that were stopped or asked to stop.
             */
            cancelled: number | string;
        };
        /** @description The documents of a dataset a request is about. */
        IngestionDocumentsRequest: {
            /** @description The documents; at most int IngestionDocumentsRequest.MaximumDocuments. */
            documentIds: unknown[];
        };
        /** @description A message of an ingestion run, for people to read. It never holds the document's content. */
        IngestionMessageDto: {
            /**
             * Format: date-time
             * @description When.
             */
            at: string;
            /** @description `info`, `warning` or `error`. */
            level: string;
            /** @description The stage it concerns, if one. */
            stage: null | string;
            /** @description The message. */
            text: string;
        };
        /** @description An ingestion run with its stages and its messages. */
        IngestionRunDetailDto: {
            /** @description The run. */
            run: components["schemas"]["IngestionRunDto"];
            /** @description Its stages, in the order they began. */
            stages: components["schemas"]["IngestionStageDto"][];
            /** @description Its messages, oldest first. */
            messages: components["schemas"]["IngestionMessageDto"][];
        };
        /** @description An ingestion run (FR-DS-014, FR-ING-002, 010). */
        IngestionRunDto: {
            /**
             * Format: uuid
             * @description The run.
             */
            id: string;
            /** @description Its document. */
            documentId: string;
            /** @description Its dataset. */
            datasetId: string;
            /** @description What started it, one of IngestionTriggers. */
            trigger: string;
            /** @description `queued`, `running`, `succeeded`, `failed` or `cancelled`. */
            status: string;
            /** @description The stage it is at, while it runs, or the one it failed at. */
            stage: null | string;
            /**
             * Format: int32
             * @description From 0 to 100.
             */
            progress: number | string;
            /**
             * Format: int32
             * @description How many times it has begun.
             */
            attempt: number | string;
            /**
             * Format: int32
             * @description The generation of index records it builds.
             */
            targetGeneration: number | string;
            /** @description The hash of the effective configuration it runs with. */
            configHash: string;
            /**
             * Format: date-time
             * @description When it was created.
             */
            createdAt: string;
            /**
             * Format: date-time
             * @description When it last began.
             */
            startedAt: null | string;
            /**
             * Format: date-time
             * @description When it ended.
             */
            finishedAt: null | string;
            /** @description Why it failed. */
            error: null | string;
            /**
             * Format: int64
             * @description A number that grows with every change of any run, by which a progress stream resumes.
             */
            version: number | string;
        };
        /** @description A stage of an ingestion run, as the ingestion log shows it. */
        IngestionStageDto: {
            /** @description The stage: `begin`, `parse`, `chunk`, `enrich`, `compile` or `index`. */
            stage: string;
            /** @description Where it stands: `running`, `succeeded` or `failed`. */
            status: string;
            /**
             * Format: date-time
             * @description When it began.
             */
            startedAt: string;
            /**
             * Format: date-time
             * @description When it ended.
             */
            finishedAt: null | string;
            /**
             * Format: int64
             * @description How long it took.
             */
            durationMs: null | number | string;
            /** @description Why it failed. */
            error: null | string;
        };
        /** @description What a batch of files and folders did. */
        ItemBatchResponse: {
            /**
             * Format: int32
             * @description The items it changed.
             */
            affected: number | string;
            /** @description The items it could not change, each with why. */
            failures: components["schemas"]["ItemFailure"][];
        };
        /** @description An item a batch could not change. */
        ItemFailure: {
            /**
             * Format: uuid
             * @description The id given.
             */
            id: string;
            /** @description The error's code. */
            code: string;
            /** @description What went wrong. */
            message: string;
        };
        JsonObject: Record<string, never>;
        /** @description A link of a data source to a dataset. */
        LinkDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /**
             * Format: uuid
             * @description Its data source.
             */
            dataSource: string;
            /** @description Its dataset. */
            dataset: string;
            /** @description How often it syncs. */
            schedule: string;
            /** @description How often it prunes. */
            pruneSchedule: string;
            /** @description Whether a document brought in is parsed at once. */
            autoParse: boolean;
            /** @description Whether a prune may remove more than 30 % without asking. */
            allowLargeDeletions: boolean;
            /** @description `active` or `paused`. */
            status: string;
            /**
             * Format: date-time
             * @description When it was created.
             */
            createdAt: string;
            /** @description What of the source it brings in; all of it when null. */
            scope?: unknown;
            /** @description The time zone of a cron schedule. */
            timeZone?: null | string;
            /**
             * Format: date-time
             * @description When it syncs next.
             */
            nextSyncAt?: null | string;
            /**
             * Format: date-time
             * @description When its last sync finished.
             */
            lastSyncAt?: null | string;
            /**
             * Format: int32
             * @description How many of the source's items it holds.
             */
            items?: number | string;
            /** @description The name of the link's data source, as the dataset's list of its sources shows it. */
            dataSourceName?: null | string;
        };
        /** @description Files to link to datasets (FR-FILE-003): each link makes a document of the file in the dataset. */
        LinkFilesRequest: {
            /** @description The files. */
            fileIds: string[];
            /** @description The datasets. */
            datasetIds: unknown[];
            /**
             * @description Whether the documents are parsed at once.
             * @default false
             */
            autoParse: boolean;
        };
        /** @description What linking made. */
        LinkFilesResponse: {
            /** @description The documents made. */
            documents: components["schemas"]["DocumentDto"][];
            /** @description The files or datasets it could not link, each with why. */
            failures: components["schemas"]["ItemFailure"][];
        };
        /** @description A link of a data source to a dataset, or its settings to replace (FR-CON-003). */
        LinkRequest: {
            /** @description The dataset the source's items become documents of. */
            dataset: string;
            /** @description What of the source to bring in, as the connector's settings of a scope describe it (a prefix, a folder, a query); all of it when left out. */
            scope?: unknown;
            /** @description How often it syncs: an interval such as `30m`, `2h` or `1d` (at least 5 minutes), or a cron expression of five fields; every 30 minutes when left out. */
            schedule?: null | string;
            /** @description The time zone of a cron schedule, as an IANA id such as `Europe/London`; UTC when left out. */
            timeZone?: null | string;
            /** @description How often removed items are pruned, as the schedule is written; daily when left out. */
            pruneSchedule?: null | string;
            /** @description Whether a document brought in is parsed at once; true when left out. */
            autoParse?: null | boolean;
            /** @description Whether a prune may remove more than 30 % of the link's documents without asking; false when left out. */
            allowLargeDeletions?: null | boolean;
        };
        /** @description The manual changes to a document's chunks, which a re-parse drops (FR-CHK-006). */
        ManualEditSummary: {
            /**
             * Format: int32
             * @description The chunks changed by hand.
             */
            edited: number | string;
            /**
             * Format: int32
             * @description The chunks added by hand.
             */
            added: number | string;
            /**
             * Format: int32
             * @description The chunks taken out of retrieval.
             */
            disabled: number | string;
            /**
             * Format: int32
             * @description The chunks deleted.
             */
            deleted: number | string;
            /**
             * Format: int32
             * @description The chunks with any manual change, each once.
             */
            total: number | string;
            /**
             * Format: int32
             * @description The documents with manual changes.
             * @default 0
             */
            documents: number | string;
        };
        /** @description A memory. */
        MemoryDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /** @description Its name. */
            name: string;
            /** @description What it is for. */
            description: null | string;
            /** @description The embedding model. */
            embeddingModel: string;
            /** @description The chat model of the extraction; null for the workspace's default. */
            chatModel: null | string;
            /** @description The types it keeps, raw first. */
            types: string[];
            /**
             * Format: int64
             * @description How many bytes it holds before the oldest are forgotten.
             */
            sizeLimitBytes: number | string;
            /**
             * Format: int64
             * @description How many it holds.
             */
            sizeBytes: number | string;
            /** @description How it makes room: `fifo`, the oldest first. */
            forgettingPolicy: string;
            /** @description `shared` or `per_user`. */
            isolation: string;
            /** @description How items are extracted. */
            extraction: components["schemas"]["MemoryExtractionDto"];
            /** @description `private` or `workspace`. */
            sharingScope: string;
            /** @description Who created it. */
            ownerSubject: string;
            /** @description Whether it holds messages, which fixes its embedding model and types. */
            locked: boolean;
            /**
             * Format: int64
             * @description How many raw messages it holds.
             */
            messages: number | string;
            /**
             * Format: int64
             * @description How many items it holds.
             */
            items: number | string;
            /**
             * Format: date-time
             * @description When it was created.
             */
            createdAt: string;
            /**
             * Format: date-time
             * @description When its settings last changed.
             */
            updatedAt: string;
        };
        /** @description How a memory's items are extracted. */
        MemoryExtractionDto: {
            /**
             * Format: double
             * @description The sampling temperature.
             */
            temperature: number | string;
            /** @description The prompts of each extracted type, by type. */
            prompts: {
                [key: string]: components["schemas"]["MemoryPromptDto"];
            };
        };
        /** @description How items are extracted (FR-MEM-005). */
        MemoryExtractionRequest: {
            /**
             * Format: double
             * @description The sampling temperature, from 0 to 1; 0 when left out.
             */
            temperature?: null | number | string;
            /** @description The prompts of each extracted type that differ from its defaults. */
            prompts?: null | {
                [key: string]: components["schemas"]["MemoryPromptRequest"];
            };
        };
        /** @description What forgetting a user removed from one memory (C6.4). */
        MemoryForgetCount: {
            /**
             * Format: uuid
             * @description The memory.
             */
            id: string;
            /** @description Its name. */
            name: string;
            /**
             * Format: int32
             * @description The user's messages removed.
             */
            messages: number | string;
            /**
             * Format: int32
             * @description The items removed: the user's, and other users' left with no source in a memory that is not shared.
             */
            items: number | string;
        };
        /** @description The totals of forgetting a user. */
        MemoryForgetTotal: {
            /**
             * Format: int32
             * @description The messages removed.
             */
            messages: number | string;
            /**
             * Format: int32
             * @description The items removed.
             */
            items: number | string;
        };
        /** @description An item of a memory (FR-MEM-008). */
        MemoryItemDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /** @description `semantic`, `episodic` or `procedural`. */
            type: string;
            /** @description What it says. */
            content: string;
            /** @description The messages it was extracted from. */
            sourceMessageIds: string[];
            /** @description The end user it is about. */
            endUser: null | string;
            /** @description The agent whose run it came from. */
            agentId: null | string;
            /** @description The session it came from. */
            sessionId: null | string;
            /**
             * Format: date-time
             * @description When what it says happened or was said.
             */
            at: string;
            /**
             * Format: date-time
             * @description From when it holds.
             */
            validFrom: null | string;
            /**
             * Format: date-time
             * @description Until when it holds.
             */
            validTo: null | string;
            /** @description Whether it was forgotten, which keeps it out of every search. */
            forgotten: boolean;
            /**
             * Format: int32
             * @description How many bytes it counts for.
             */
            sizeBytes: number | string;
            /**
             * Format: date-time
             * @description When it was extracted.
             */
            createdAt: string;
            /**
             * Format: date-time
             * @description When it last changed.
             */
            updatedAt: string;
            /**
             * Format: double
             * @description How well it matched a search; null in a list.
             */
            score?: null | number | string;
        };
        /** @description Where an item came from: the messages it was extracted from that the memory still holds. */
        MemoryItemSourceDto: {
            item: components["schemas"]["MemoryItemDto"];
            /** @description Its source messages, in order. */
            messages: components["schemas"]["MemoryMessageDto"][];
            /**
             * Format: int32
             * @description How many of them were forgotten since.
             */
            missing: number | string;
        };
        /** @description A raw message of a memory. */
        MemoryMessageDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /**
             * Format: int64
             * @description Its place among the memory's messages, from 1.
             */
            seq: number | string;
            /** @description Who said it. */
            role: string;
            /** @description What was said. */
            content: string;
            /** @description The agent whose run said or heard it. */
            agentId: null | string;
            /** @description The session it was said in. */
            sessionId: null | string;
            /** @description The end user it is about. */
            endUser: null | string;
            /**
             * Format: date-time
             * @description When it was said.
             */
            at: string;
            /**
             * Format: date-time
             * @description When its items were extracted; null while they wait.
             */
            extractedAt: null | string;
            /**
             * Format: int32
             * @description How many bytes it counts for.
             */
            sizeBytes: number | string;
        };
        /** @description A message to write to a memory (FR-MEM-006). */
        MemoryMessageInput: {
            /** @description `user` or `assistant`. */
            role: string;
            /** @description What was said. */
            content: string;
            /** @description The agent whose run said or heard it. */
            agentId?: null | string;
            /** @description The session it was said in. */
            sessionId?: null | string;
            /** @description The end user it is about. */
            endUser?: null | string;
            /**
             * Format: date-time
             * @description When it was said; now when left out.
             */
            at?: null | string;
        };
        /** @description The prompts the extraction of one type uses. */
        MemoryPromptDto: {
            /** @description What the model is told it does. */
            systemPrompt: string;
            /** @description The request with the messages. */
            userPrompt: string;
            /** @description Whether they differ from the type's defaults. */
            custom: boolean;
        };
        /** @description The prompts of the extraction of one type; a prompt left out is the type's default. */
        MemoryPromptRequest: {
            /** @description What the model is told it does. */
            systemPrompt?: null | string;
            /** @description The request with the messages, at `{messages}`. */
            userPrompt?: null | string;
        };
        /** @description A memory as it is created or replaced (FR-MEM-001). */
        MemoryRequest: {
            /** @description Its name. */
            name: string;
            /** @description What it is for. */
            description?: null | string;
            /** @description The embedding model, as `model@instance@provider`; the workspace's default when left out. */
            embeddingModel?: null | string;
            /** @description The chat model of the extraction; the workspace's default when left out. */
            chatModel?: null | string;
            /** @description The types it keeps; raw and semantic when left out. Raw is always among them. */
            types?: null | string[];
            /**
             * Format: int64
             * @description How many bytes it holds before the oldest are forgotten; the largest allowed when left out.
             */
            sizeLimitBytes?: null | number | string;
            /** @description `shared`, the default, or `per_user`. */
            isolation?: null | string;
            extraction?: null | components["schemas"]["MemoryExtractionRequest"];
            /** @description `private` or `workspace`; a new memory's is private and a memory's own is kept when left out. */
            sharingScope?: null | string;
        };
        /** @description A search of a memory's items from the API. */
        MemorySearchRequest: {
            /** @description What to look for. */
            query: string;
            /** @description The types to search; every type the memory keeps when left out. */
            types?: null | string[];
            /** @description Only what this agent's runs wrote. */
            agentId?: null | string;
            /** @description Only what was written in this session. */
            sessionId?: null | string;
            /** @description Only what is about this end user. */
            endUser?: null | string;
            /**
             * Format: date-time
             * @description Only what happened at or after this.
             */
            from?: null | string;
            /**
             * Format: date-time
             * @description Only what happened at or before this.
             */
            to?: null | string;
            /**
             * Format: int32
             * @description How many to return, 1 to 50; 5 when left out.
             */
            topN?: null | number | string;
        };
        /** @description Messages written: they are kept at once, and their items are extracted in the background. */
        MemoryWriteReceipt: {
            /**
             * Format: uuid
             * @description The memory.
             */
            memory: string;
            /** @description The ids of the messages, in order. */
            messages: string[];
        };
        /** @description Tags merged into one, in every chunk that carries any of them. */
        MergeTagsRequest: {
            /** @description The tags merged. */
            tags: string[];
            /** @description The tag they become. */
            into: string;
        };
        /** @description A condition of a metadata filter. */
        MetadataCondition: {
            /** @description The metadata field. */
            key: string;
            /** @description One of IReadOnlyList&lt;string&gt; MetadataCondition.Operators. */
            operator: string;
            /** @description The value compared with, a list for `in` and `not in`; none for `is empty` and `is not empty`. */
            value?: unknown;
        };
        /** @description A generated metadata field of a dataset (FR-DS-012). */
        MetadataFieldDefinition: {
            /** @description The field's name, as filters name it: a letter or an underscore, then letters, digits or underscores. */
            name: string;
            /** @description `text`, `number`, `date`, `boolean` or `list`. */
            type: string;
            /** @description What it means, which the model is told. */
            description?: null | string;
            /** @description The values it may take; any when none. */
            values?: null | string[];
        };
        /** @description A metadata field of a dataset (FR-DS-011): configured, or held by its documents, or both. */
        MetadataFieldSummary: {
            /** @description Its name. */
            name: string;
            /** @description `text`, `number`, `date`, `boolean` or `list`; that of its values where it is not configured. */
            type: string;
            /** @description Its description, where it is configured. */
            description: null | string;
            /** @description Whether the dataset's enrichment generates it. */
            configured: boolean;
            /**
             * Format: int32
             * @description The documents that have a value of it.
             */
            documents: number | string;
            /** @description Its most frequent values, at most 50, with their counts. */
            values: components["schemas"]["MetadataValueCount"][];
        };
        /** @description A change to a metadata field of a dataset; a part left out is kept. */
        MetadataFieldUpdate: {
            /** @description Its new name, which every document's value moves to. */
            name?: null | string;
            /** @description Its new type. */
            type?: null | string;
            /** @description Its new description. */
            description?: null | string;
            /** @description The values it may take; none for any. */
            values?: null | string[];
        };
        /**
         * @description The metadata filter of a retrieval (FR-RET-013; design document 06, section 4): `manual` conditions as given,
         *     or conditions a model draws from the question over the datasets' metadata fields, `auto` over all of them and
         *     `semi` over IReadOnlyList&lt;string&gt;? MetadataFilterSettings.Fields alone.
         */
        MetadataFilterSettings: {
            /** @description `manual`, `auto` or `semi`. */
            mode: string;
            /** @description The conditions of the manual mode. */
            conditions?: null | components["schemas"]["MetadataCondition"][];
            /**
             * @description How the conditions combine: `and` or `or`.
             * @default and
             */
            logic: string;
            /** @description The fields the semi-automatic mode may filter on. */
            fields?: null | string[];
        };
        /** @description The metadata of a dataset's documents (FR-DS-011). */
        MetadataSummary: {
            /**
             * Format: int32
             * @description The documents of the dataset.
             */
            documents: number | string;
            /** @description The union of the fields, configured and held, by name. */
            fields: components["schemas"]["MetadataFieldSummary"][];
        };
        /** @description A request of `tools/search-metadata`. */
        MetadataToolRequest: {
            /** @description The datasets searched. */
            datasets: unknown[];
            /** @description At least one condition. */
            conditions: components["schemas"]["MetadataCondition"][];
            /**
             * @description `and` or `or`.
             * @default and
             */
            logic: null | string;
            /** @description Only these documents of the datasets. */
            documents?: null | unknown[];
        };
        /** @description A change to the metadata of documents of a dataset (FR-DS-011). */
        MetadataUpdateRequest: {
            /** @description The documents, at most 500. */
            documentIds: unknown[];
            /** @description The values to give them, by field. */
            set?: null | Record<string, never>;
            /** @description The fields to take from them. */
            remove?: null | string[];
        };
        /** @description What a change to documents' metadata did. */
        MetadataUpdateResponse: {
            /**
             * Format: int32
             * @description The documents it changed.
             */
            affected: number | string;
            /** @description The ids it was given that name no document of the dataset. */
            notFound: unknown[];
        };
        /** @description A value of a metadata field, and the documents that have it. */
        MetadataValueCount: {
            /** @description The value, as text. */
            value: string;
            /**
             * Format: int32
             * @description The documents.
             */
            count: number | string;
        };
        /** @description Files and folders to move into a folder (FR-FILE-005). */
        MoveItemsRequest: {
            /** @description The files. */
            fileIds?: null | string[];
            /** @description The folders, with everything in them. */
            folderIds?: null | string[];
            /**
             * Format: uuid
             * @description The folder to move them into; the root when not given.
             */
            targetFolderId?: null | string;
        };
        /** @description A document whose compiled structure matches a query, with a short outline (design document 06, section 14.1, `navigate_tree`). */
        NavigatedDocument: {
            /** @description Its dataset. */
            dataset: string;
            /** @description The document. */
            document: string;
            /** @description The title of its compiled structure, or of its first section. */
            title: string;
            /** @description Its top sections or tree nodes, in order, at most a few. */
            outline: string[];
            /**
             * Format: double
             * @description How well it matches: the share of the query's words its structure holds.
             */
            score: number | string;
        };
        /** @description A request of `tools/navigate-tree`. */
        NavigateToolRequest: {
            /** @description The datasets searched. */
            datasets: unknown[];
            /** @description What to look for. */
            query: null | string;
            /** @description Only these documents of the datasets. */
            documents?: null | unknown[];
        };
        /** @description A directory or a document of a dataset's skills directory (FR-KC-016). */
        NavigationNodeDto: {
            /**
             * Format: uuid
             * @description The artifact's id, by which its children are asked for.
             */
            id: string;
            /** @description Its title. */
            title: string;
            /** @description What it holds. */
            summary: string;
            /** @description The document of a leaf. */
            document: string;
            /**
             * Format: int32
             * @description How many it holds; none for a leaf.
             */
            children: number | string;
        };
        /** @description An OAuth flow to start. */
        OAuthStartRequest: {
            /**
             * Format: uri
             * @description The page of the web client to return to once the source answered; the data source's page when left out.
             */
            returnUrl?: null | string;
        };
        /** @description Where to send the user to give the source consent (FR-CON-002). */
        OAuthStartResponse: {
            /**
             * Format: uri
             * @description The source's consent page, with the flow's state and proof.
             */
            authorizationUrl: string;
        };
        /** @description An ontology a template may name (`GET /catalog/ontologies`, C4.10): a built-in one or the tenant's current version. */
        OntologyCatalogueItem: {
            /** @description Its reference, such as `builtin/legal@1` or `contracts@3`. */
            reference: string;
            /** @description Its identity, `sha256:…`. */
            identity: string;
            /** @description What it is for. */
            description: null | string;
            /** @description Whether it is built in. */
            builtIn: boolean;
            /** @description Its entity types. */
            entityTypes: components["schemas"]["OntologyEntityItem"][];
            /** @description Its relation types. */
            relationTypes: components["schemas"]["OntologyRelationItem"][];
        };
        /** @description An entity type of an ontology, as the catalogue lists it. */
        OntologyEntityItem: {
            /** @description Its name. */
            name: string;
            /** @description What it is. */
            description: null | string;
            /** @description The other names it is found by. */
            aliases: string[];
            /** @description Its attributes' names. */
            attributes: string[];
        };
        /** @description A relation type of an ontology, as the catalogue lists it. */
        OntologyRelationItem: {
            /** @description Its name. */
            name: string;
            /** @description The entity types it starts at; any when empty. */
            from: string[];
            /** @description The entity types it ends at; any when empty. */
            to: string[];
            /** @description Whether it holds both ways. */
            symmetric: boolean;
        };
        /** @description An operation as a client follows it. */
        OperationResponse: {
            /**
             * Format: uuid
             * @description The operation's id.
             */
            id: string;
            /** @description What it does. */
            kind: string;
            /** @description Where it stands: `running`, `succeeded` or `failed`. */
            status: string;
            /**
             * Format: int32
             * @description From 0 to 100.
             */
            progress: number | string;
            /** @description The last message of its progress. */
            message: null | string;
            /** @description The resource it is about, if any. */
            resource: null | string;
            /** @description Its result, as JSON text, once it has succeeded. */
            result: null | string;
            /** @description The code of the error that ended it, once it has failed. */
            errorCode: null | string;
            /** @description The message of that error. */
            errorMessage: null | string;
            /**
             * Format: date-time
             * @description When it started.
             */
            createdAt: string;
            /**
             * Format: date-time
             * @description When it last changed.
             */
            updatedAt: string;
        };
        /** @description A page of a list, with the cursor of the next page when there is one. */
        PageOfArtifactDto: {
            /** @description The items. */
            items: components["schemas"]["ArtifactDto"][];
            /** @description The cursor of the next page; null on the last. */
            nextCursor: null | string;
            /**
             * Format: int64
             * @description The number of items of the whole list, when it was asked for.
             */
            total: null | number | string;
        };
        /** @description A page of a list, with the cursor of the next page when there is one. */
        PageOfChunkView: {
            /** @description The items. */
            items: components["schemas"]["ChunkView"][];
            /** @description The cursor of the next page; null on the last. */
            nextCursor: null | string;
            /**
             * Format: int64
             * @description The number of items of the whole list, when it was asked for.
             */
            total: null | number | string;
        };
        /** @description A page of a list, with the cursor of the next page when there is one. */
        PageOfDatasetDto: {
            /** @description The items. */
            items: components["schemas"]["DatasetDto"][];
            /** @description The cursor of the next page; null on the last. */
            nextCursor: null | string;
            /**
             * Format: int64
             * @description The number of items of the whole list, when it was asked for.
             */
            total: null | number | string;
        };
        /** @description A page of a list, with the cursor of the next page when there is one. */
        PageOfDocumentDto: {
            /** @description The items. */
            items: components["schemas"]["DocumentDto"][];
            /** @description The cursor of the next page; null on the last. */
            nextCursor: null | string;
            /**
             * Format: int64
             * @description The number of items of the whole list, when it was asked for.
             */
            total: null | number | string;
        };
        /** @description A page of a list, with the cursor of the next page when there is one. */
        PageOfIngestionRunDto: {
            /** @description The items. */
            items: components["schemas"]["IngestionRunDto"][];
            /** @description The cursor of the next page; null on the last. */
            nextCursor: null | string;
            /**
             * Format: int64
             * @description The number of items of the whole list, when it was asked for.
             */
            total: null | number | string;
        };
        /** @description A page of a list, with the cursor of the next page when there is one. */
        PageOfMemoryItemDto: {
            /** @description The items. */
            items: components["schemas"]["MemoryItemDto"][];
            /** @description The cursor of the next page; null on the last. */
            nextCursor: null | string;
            /**
             * Format: int64
             * @description The number of items of the whole list, when it was asked for.
             */
            total: null | number | string;
        };
        /** @description A page of a list, with the cursor of the next page when there is one. */
        PageOfMemoryMessageDto: {
            /** @description The items. */
            items: components["schemas"]["MemoryMessageDto"][];
            /** @description The cursor of the next page; null on the last. */
            nextCursor: null | string;
            /**
             * Format: int64
             * @description The number of items of the whole list, when it was asked for.
             */
            total: null | number | string;
        };
        /** @description A block of a document's parsed output (FR-CHK-007). */
        ParsedBlockView: {
            /**
             * Format: int32
             * @description Its place in reading order.
             */
            order: number | string;
            /** @description `heading`, `paragraph`, `listItem`, `table`, `figure`, `formula`, `code`, `headerFooter`, `mediaSegment` or `record`. */
            kind: string;
            /** @description Its text. */
            text: string;
            /**
             * Format: int32
             * @description The page it is on, counted from zero, where it has one.
             */
            page: null | number | string;
            /** @description Its bounding box on the page, as left, top, right and bottom, where it has one. */
            box: null | (number | string)[];
            /**
             * Format: int32
             * @description The level of a heading, or the depth of a list item.
             */
            level: null | number | string;
        };
        /** @description The parsed output of a document's active generation, before chunking (FR-CHK-007). */
        ParsedDocumentView: {
            /**
             * Format: int32
             * @description The generation it was parsed for.
             */
            generation: number | string;
            /** @description The parser that read it. */
            parserId: string;
            /**
             * Format: int32
             * @description Its pages, where it has pages.
             */
            pageCount: null | number | string;
            /** @description Its blocks in reading order. */
            blocks: components["schemas"]["ParsedBlockView"][];
        };
        /** @description A parser as the catalogue lists it (FR-PARSE-014): what it is, and whether it can be used in the workspace now. */
        ParserCatalogItem: {
            /** @description Its id, as a dataset or document names it. */
            id: string;
            /** @description Its name for people. */
            displayName: string;
            /** @description Its version. */
            version: string;
            /** @description The formats it reads. */
            formats: string[];
            /** @description Where it runs: `inProcess`, `parserHost` or `remote`. */
            isolation: string;
            /** @description Whether its blocks carry positions. */
            producesPositions: boolean;
            /** @description The kinds of model it calls, such as `vision`; none for most. */
            requiredModels: string[];
            /** @description Whether it can be used now: its plugin is loaded, its configuration valid, and the models it calls have a default. */
            available: boolean;
            /** @description Why it cannot, when it cannot. */
            reason: null | string;
            /** @description The JSON Schema of its settings. */
            optionsSchema: unknown;
        };
        /** @description How a parser reads the documents of a dataset. */
        ParserSettings: {
            /** @description The pages to read, such as `1-10,15`; every page when not given. */
            pageRanges?: null | string;
            /** @description Whether the text of images is recognised (FR-PARSE-026); on when not given. */
            ocr?: null | boolean;
            vision?: null | components["schemas"]["VisionSettings"];
            /** @description The speech-to-text model of audio (`model@instance@provider`, FR-PARSE-027); the workspace's default when not given. */
            speechModel?: null | string;
            /** @description A parser of the catalogue to read every file with, such as `vision.pdf` (FR-PARSE-013); the one each format selects when not given, or when it cannot read the file. */
            parserId?: null | string;
        };
        /** @description How a dataset turns its documents into chunks (FR-DS-006): a built-in template with its settings. */
        ParsingMode: {
            /** @description The built-in template, such as `general` or `one`. */
            template: string;
            /** @description The parser's settings. */
            parser: components["schemas"]["ParserSettings"];
            /** @description The chunker's settings. */
            chunker: components["schemas"]["ChunkerSettings"];
            /** @description The indexer's settings. */
            indexer: components["schemas"]["IndexerSettings"];
            enrichment?: null | components["schemas"]["EnrichmentSettings"];
        };
        PluginInfo: {
            id: string;
            displayName: string;
            version: string;
            status: string;
            implements: string[];
            health: null | string;
        };
        PluginInventoryEntry: {
            id: string;
            displayName: string;
            version: string;
            contractVersion: string;
            kind: string;
            origin: string;
            stability: string;
            license: null | string;
            status: string;
            implements: string[];
            providers: components["schemas"]["PluginProviderEntry"][];
            health: null | string;
            healthDescription: null | string;
            /** Format: date-time */
            healthCheckedAt: null | string;
            configuration: string;
            configurationErrors: string[];
        };
        PluginProviderEntry: {
            port: string;
            key: string;
            selected: boolean;
        };
        /** @description An RFC 9457 problem document. */
        Problem: {
            type?: string;
            title?: string;
            /** Format: int32 */
            status?: number;
            detail?: string;
            instance?: string;
            /** @description The stable code of the error; see x-error-codes. */
            code?: string;
            traceId?: string;
            /** @description Whether the same request may succeed later. */
            retryable?: boolean;
            /** @description The messages by field, for a validation error. */
            errors?: {
                [key: string]: string[];
            };
        };
        /** @description What applying a profile did, or would do in a dry run (C5.10). */
        ProfileApplyResponse: {
            /** @description The profile's reference. */
            profile: string;
            /** @description Whether it was a dry run. */
            dryRun: boolean;
            /** @description The templates it uses. */
            templates: components["schemas"]["AppliedTemplate"][];
            /** @description The dataset's ingestion pins it set, in order. */
            ingestionPins: string[];
            /**
             * Format: int32
             * @description How many documents' configuration the pins changed; null in a dry run.
             */
            affectedDocuments: null | number | string;
            /** @description The retrieval template answers and retrieval name to retrieve by the profile's architecture. */
            retrieval: null | string;
            /** @description Why it could not be applied; empty when it was. */
            findings: components["schemas"]["TemplateFinding"][];
        };
        /** @description A profile of the catalogue (C5.10): what a designer shows, with a form drawn from its parameters' schema. */
        ProfileCatalogItem: {
            /** @description Its reference. */
            name: string;
            /** @description Its RAG architecture. */
            architecture: string;
            /** @description What it does. */
            description: null | string;
            /** @description A line for a card. */
            summary: null | string;
            /** @description The JSON Schema of its parameters. */
            parameters: unknown;
            /** @description What the datasets and the host must offer. */
            requires: string[];
            /** @description Whether this host can serve it. */
            available: boolean;
            /** @description Why not, when it cannot. */
            unavailable: null | string;
        };
        ProviderHealthResponse: {
            instance: string;
            state: string;
            /** Format: date-time */
            since: string;
        };
        /** @description A request to publish the draft. */
        PublishRequest: {
            /** @description The hash of the draft the caller means to publish. */
            draftHash: string;
            /** @description Notes for the version. */
            notes?: null | string;
        };
        /** @description What publishing gave. */
        PublishResponse: {
            /** @description The template's name. */
            name: string;
            /** @description Its kind. */
            kind: string;
            /**
             * Format: int32
             * @description The version's number.
             */
            version: number | string;
            /** @description Its identity, `sha256:…`. */
            identity: string;
            /** @description True when the draft had the latest version's identity, which is returned. */
            unchanged: boolean;
            /** @description What it pinned. */
            refs: unknown;
            /**
             * Format: date-time
             * @description When.
             */
            publishedAt: string;
            /** @description Who. */
            publishedBy: string;
            /** @description Warnings the publication found. */
            findings: components["schemas"]["TemplateFinding"][];
        };
        /**
         * @description An upload a content scanner flagged (FR-FILE-008): kept apart, never parsed or served, and listed for the workspace's
         *     owners and admins until the retention removes it.
         */
        QuarantinedUploadDto: {
            /**
             * Format: uuid
             * @description Its id, which the refused upload's problem names as `quarantineId`.
             */
            id: string;
            /** @description The name it was uploaded under. */
            fileName: string;
            /** @description The media type the platform detected. */
            mediaType: string;
            /** @description The SHA-256 of its content. */
            sha256: string;
            /**
             * Format: int64
             * @description Its size.
             */
            sizeBytes: number | string;
            /** @description What the scanner found. */
            threat: string;
            /** @description The scanner that found it. */
            scanner: null | string;
            /** @description How it arrived: `upload`, `file`, `import` or `connector`. */
            source: string;
            /** @description Who uploaded it, when a person did. */
            uploadedBy: null | string;
            /**
             * Format: date-time
             * @description When it was quarantined.
             */
            quarantinedAt: string;
        };
        QueueStatus: {
            queue: string;
            /** Format: int64 */
            ready: number | string;
            /** Format: int64 */
            leased: number | string;
            /** Format: int64 */
            delayed: number | string;
            /** Format: int64 */
            deadLettered: number | string;
            /** Format: double */
            oldestReadySeconds: null | number | string;
            error: null | string;
        };
        /** @description A quota as the workspace and the administration see it. */
        QuotaResponse: {
            /** @description The kind: `storage`, `documents`, `pagesPerMonth`, `tokensPerMonth` or `concurrentRuns`. */
            kind: string;
            /**
             * Format: int64
             * @description The current use: bytes, documents, pages, tokens or runs.
             */
            used: number | string;
            /**
             * Format: int64
             * @description Where a warning is given, if anywhere.
             */
            softLimit: null | number | string;
            /**
             * Format: int64
             * @description Where new work is refused, if anywhere.
             */
            hardLimit: null | number | string;
            /**
             * Format: date
             * @description The first day of the counted period, for a monthly quota.
             */
            periodStart: null | string;
            /** @description `ok`, `warning` (at or past the soft limit) or `exceeded` (at or past the hard limit). */
            state: string;
            /** @description Whether the workspace has limits of its own, rather than the platform's defaults. */
            overridden: boolean;
        };
        /** @description One result: a chunk with where it comes from and the parts of its relevance (FR-RET-016). */
        RankedChunk: {
            /** @description The chunk's id. */
            id: string;
            /** @description Its kind, as the index names it. */
            kind: string;
            /** @description Its text. */
            text: string;
            /** @description Its text with the matched terms between `&lt;em&gt;` and `&lt;/em&gt;` and every other markup character escaped; null when highlighting is off. */
            highlightedText: null | string;
            /** @description Its document. */
            document: string;
            /** @description The document's name. */
            documentName: string;
            /** @description Its dataset. */
            dataset: string;
            /** @description The pages it comes from. */
            pages: (number | string)[];
            /** @description Where on those pages, as the parser gave them (JSON); null when the document has no layout. */
            positions: unknown;
            /** @description The blob key of its image, for a figure. */
            imageRef: null | string;
            /** @description The headings above it. */
            headingPath: string[];
            /** @description The document's metadata (a JSON object); null when it has none. */
            metadata: unknown;
            /**
             * Format: uri
             * @description Where the document came from, for one a connector or a crawl brought in.
             */
            sourceUrl: null | string;
            /**
             * Format: double
             * @description Its final relevance.
             */
            relevance: number | string;
            /**
             * Format: double
             * @description Its keyword similarity, from 0 to 1.
             */
            keywordSimilarity: number | string;
            /**
             * Format: double
             * @description Its vector similarity, from 0 to 1.
             */
            semanticSimilarity: number | string;
            /**
             * Format: double
             * @description What its rank features added.
             */
            featureBoost: number | string;
            /** @description How the result came beyond the search: `graph` for a chunk the graph expansion added, `structure` for one widened to its section, `entity` for one the graph strategy read through an entity; null otherwise. */
            via?: null | string;
            /** @description For a chunk that came through an entity (`Via` is `entity`), the entity or the relation it is a source of, as words: "Annual leave approved by Manager" (C5.5). */
            viaRelation?: null | string;
            /** @description A signed handle of the passage, which a host sends back to cite or read it again (L08, section 7). */
            ref?: null | string;
            grade?: null | components["schemas"]["ChunkGrade"];
        };
        /** @description A request of `tools/read-chunks`. */
        ReadChunksToolRequest: {
            /** @description The datasets the document is in. */
            datasets: unknown[];
            /** @description The document. */
            document: string;
            /** @description One to twenty chunk identifiers. */
            chunks: string[];
            /**
             * Format: int32
             * @description How many neighbours on each side, from 0 to 5.
             * @default 0
             */
            neighbours: number | string;
        };
        /** @description A request to ingest again the documents whose configuration changed (L05, section 6). */
        ReapplyRequest: {
            /**
             * @description Only count them.
             * @default false
             */
            dryRun: boolean;
            /** @description The documents to consider; all the dataset's ingested documents when absent. */
            documentIds?: null | unknown[];
        };
        /** @description Which documents' effective configuration differs from the one they were last ingested with. */
        ReapplyResponse: {
            /** @description Those documents. */
            changed: unknown[];
            /**
             * Format: int32
             * @description How many considered documents need nothing.
             */
            unchanged: number | string;
            /** @description The runs started; empty for a dry run. */
            runs: components["schemas"]["IngestionRunDto"][];
        };
        /** @description Embeds every chunk of a dataset again with another model (FR-DS-004). */
        ReembedRequest: {
            /** @description The embedding model, as `model@instance@provider`. */
            model: string;
        };
        /** @description What to regenerate (FR-KC-023): every artifact of the dataset, those of a kind, or those of a document. */
        RegenerateArtifactsRequest: {
            /** @description The kind of artifact; every kind when not given. */
            kind?: null | string;
            /** @description The document; every document when not given. */
            document?: string;
        };
        /** @description What a regeneration asked for. */
        RegenerateArtifactsResponse: {
            /**
             * Format: int32
             * @description How many compilations were queued.
             */
            enqueued: number | string;
        };
        /** @description A new name for a file or folder. */
        RenameRequest: {
            /** @description The name. */
            name: string;
        };
        /** @description A tag renamed in every chunk that carries it. */
        RenameTagRequest: {
            /** @description The tag's name now. */
            from: string;
            /** @description Its new name. */
            to: string;
        };
        /** @description A grant of a role on a resource, as the API shows it. */
        ResourceGrantDto: {
            /**
             * Format: uuid
             * @description The grant's id.
             */
            id: string;
            /** @description The kind of resource. */
            resourceKind: string;
            /** @description The resource's id. */
            resourceId: string;
            /** @description `user` or `group`. */
            principalKind: string;
            /** @description The user's subject or the group's name, as the identity provider's tokens name them. */
            principalId: string;
            /** @description `viewer`, `editor` or `admin`. */
            role: string;
            /**
             * Format: date-time
             * @description When it was granted.
             */
            createdAt: string;
            /** @description The principal as L09 writes it: `user:&lt;subject&gt;` or `group:&lt;group&gt;`. */
            principal?: null | string;
        };
        /** @description A grant to make, or to change when the principal holds one on the resource already. */
        ResourceGrantRequest: {
            /** @description `user` or `group`. */
            principalKind: string;
            /** @description The user's subject or the group's name. */
            principalId: string;
            /** @description `reader`, `editor` or `owner` (or the older `viewer`, `editor` or `admin`). */
            role: string;
        };
        /** @description A retention setting as a workspace sees it. */
        RetentionSettingResponse: {
            /** @description The category's wire name. */
            category: string;
            /** @description The setting's name. */
            setting: string;
            /** @description `days`, `hours` or `months`. */
            unit: string;
            /**
             * Format: int32
             * @description The value in effect for the workspace.
             */
            value: number | string;
            /**
             * Format: int32
             * @description The platform's value, which applies unless the workspace sets its own.
             */
            platformValue: number | string;
            /** @description Whether the workspace sets its own. */
            overridden: boolean;
            /** @description Whether a workspace may set its own; the audit log's retention is the platform's alone. */
            workspaceMayOverride: boolean;
            /** @description What the setting governs. */
            description: string;
        };
        /** @description The chunks either settings returned, by their best rank. */
        RetrievalComparisonDto: {
            chunks: components["schemas"]["ChunkRankChange"][];
        };
        /** @description One question retrieved with two settings, to compare them (FR-RET-021). */
        RetrievalComparisonRequest: {
            question: string;
            datasets: unknown[];
            first: components["schemas"]["RetrievalSettings"];
            second: components["schemas"]["RetrievalSettings"];
        };
        /** @description Who a retrieval was answered for (L01, section 4.1). */
        RetrievalIdentity: {
            /** @description The principal's kind, such as `user`, `service` or `key`. */
            kind: string;
            /** @description The principal's subject. */
            subject: string;
            /** @description Whether documents' access lists narrowed the results. */
            accessApplied: boolean;
        };
        /** @description A retrieval: a question over datasets of the current workspace. */
        RetrievalRequest: {
            /** @description The question. */
            question: string;
            /** @description The datasets to search, at least one; all of one embedding model. */
            datasets: unknown[];
            /** @description The documents to restrict the search to; null for every document of the datasets (FR-RET-011). */
            documents?: null | unknown[];
            /** @description The settings. */
            settings?: components["schemas"]["RetrievalSettings"];
            /**
             * Format: int32
             * @description How many ranked results to skip, for the pages after the first (FR-RET-017).
             */
            offset?: number | string;
            /** @description True to return what every step did (design document 06, section 1). */
            includeTrace?: boolean;
            /** @description The conversation's turns before the question, oldest first, for the multi-turn rewrite. */
            history?: null | components["schemas"]["RetrievalTurn"][];
            /** @description A retrieval template, `name@version` or `name` for the tenant's current version (L08, section 1); the request may only narrow it. */
            template?: null | string;
            /** @description The strategy, without a template: `hybrid` when left out (L08, section 1). */
            strategy?: null | string;
            /** @description The strategy's own settings, without a template; the strategy's defaults when left out. */
            strategySettings?: unknown;
            /**
             * Format: date-time
             * @description When the retrieval must have answered by; the template's or the deployment's limit when sooner.
             */
            deadline?: null | string;
        };
        /** @description What a retrieval found. */
        RetrievalResponse: {
            /** @description The page of results asked for, best first. */
            chunks: components["schemas"]["RankedChunk"][];
            /** @description The documents of every ranked result, by best score. */
            documents: components["schemas"]["DocumentAggregate"][];
            /**
             * Format: int32
             * @description How many results passed the threshold within the candidate window, over every page.
             */
            total: number | string;
            trace: null | components["schemas"]["RetrievalTrace"];
            /** @description The embedding model of the datasets searched, `model@instance@provider`, which citations embed answers with; null when none was resolved. */
            embeddingModel?: null | string;
            /** @description The strategy that answered (L08, section 1). */
            strategy?: string;
            /** @description Whether the strategy finished its work, or stopped at a bound. */
            completeness?: components["schemas"]["Completeness"];
            identity?: null | components["schemas"]["RetrievalIdentity"];
            graph?: null | components["schemas"]["GraphContext"];
            /** @description An answer the strategy produced itself, as a host's agentic retriever does (C5.7): the answer service keeps it and only checks its markers. */
            answer?: null | string;
        };
        /**
         * @description The settings of one retrieval (design document 06, section 1.1), each with the default the design gives. The steps
         *     that call a chat model (the multi-turn rewrite, keyword analysis, cross-language expansion, an automatic metadata
         *     filter) use string? RetrievalSettings.QueryModel, or the workspace's default chat model.
         */
        RetrievalSettings: {
            /**
             * Format: double
             * @description The relevance below which a result is dropped, from 0 to 1 (FR-RET-003).
             */
            similarityThreshold?: number | string;
            /**
             * Format: double
             * @description The weight of keyword similarity in the relevance, from 0 to 1; the vector weight is the rest (FR-RET-002).
             */
            keywordWeight?: number | string;
            /**
             * Format: int32
             * @description How many candidates the ranking step scores, from 1 to 1,024 (FR-RET-004).
             */
            rerankCandidates?: number | string;
            /**
             * Format: int32
             * @description How many results are returned, from 1 to int RetrievalSettings.RerankCandidates (FR-RET-004).
             */
            topN?: number | string;
            /** @description The fusion strategy of a store that does not fuse: `weighted-sum`, `rrf` or a plugin's id (FR-RET-009). */
            fusion?: string;
            /** @description The kinds of chunk to search, as the index names them; null for every kind. */
            kinds?: null | string[];
            /** @description Whether results carry their text with the matched terms marked. */
            highlight?: boolean;
            /** @description The rerank model (`model@instance@provider`) whose scores replace the vector similarity; none by default (FR-RET-005, FR-MOD-017). */
            rerankModel?: null | string;
            /** @description Whether a follow-up question is rewritten, with the conversation's last turns, into one that stands alone (FR-RET-010). */
            multiTurn?: boolean;
            /** @description Whether a model picks up to eight key terms of the question, which the keyword search adds (FR-RET-012). */
            keywordAnalysis?: boolean;
            /** @description The languages the question is also translated into and searched in, as language tags (FR-RET-012); none by default. */
            crossLanguages?: null | string[];
            metadataFilter?: null | components["schemas"]["MetadataFilterSettings"];
            /** @description Whether a child chunk found is replaced by its parent, once however many of its children were (FR-RET-014). */
            expandParents?: boolean;
            /** @description The chat model of the steps that call one (`model@instance@provider`); the workspace's default when not set. */
            queryModel?: null | string;
            /** @description Whether a result of a document with a compiled outline is widened to its enclosing section, within int RetrievalSettings.StructureBudget (FR-RET-015). */
            expandStructure?: boolean;
            /**
             * Format: int32
             * @description The most tokens a result widened to its section holds, from 64 to 8,192.
             */
            structureBudget?: number | string;
            /** @description Whether the chunks of the graph's neighbours of what the question names are added, at most a quarter of int RetrievalSettings.TopN (design document 05, section 13.3). */
            expandGraph?: boolean;
        };
        /** @description What every step of one retrieval did, for retrieval testing and telemetry. */
        RetrievalTrace: {
            /** @description The query as analysed. */
            query: string;
            /** @description The steps, in the order they ran. */
            steps: components["schemas"]["RetrievalTraceStep"][];
        };
        /** @description What one step of the pipeline did. */
        RetrievalTraceStep: {
            /** @description The step's id. */
            id: string;
            /**
             * Format: int32
             * @description Its slot.
             */
            order: number | string;
            /**
             * Format: double
             * @description How long it took, without the steps after it.
             */
            durationMs: number | string;
            /**
             * Format: int32
             * @description How many candidates there were when it handed on.
             */
            candidates: number | string;
            /** @description What it reported, such as a fallback it took. */
            notes: string[];
        };
        /** @description A turn of the conversation a question follows, for the multi-turn rewrite. */
        RetrievalTurn: {
            /** @description `user` or `assistant`. */
            role: string;
            /** @description What was said. */
            text: string;
        };
        /** @description A saved test query of a dataset. */
        SavedQueryDto: {
            /** Format: uuid */
            id: string;
            /** @description The identifier of a dataset. Its text form is `ds_` followed by 32 lower-case hexadecimal digits. */
            dataset: string;
            name: string;
            question: string;
            settings: components["schemas"]["RetrievalSettings"];
            /** Format: date-time */
            createdAt: string;
        };
        /** @description A test query to save with its settings (FR-RET-021). */
        SavedQueryRequest: {
            /** @description Its name, 1 to 200 characters. */
            name: string;
            /** @description The question. */
            question: string;
            settings?: null | components["schemas"]["RetrievalSettings"];
        };
        /** @description A draft to save (L10, section 2). */
        SaveDraftRequest: {
            /** @description The hash of the draft the change starts from; null for a template's first draft. */
            baseHash: null | string;
            /** @description The document, as JSON. */
            document: unknown;
        };
        /** @description Copies every record of the search store the hosts use into another (design document 03, section 13.1). */
        SearchMigrationRequest: {
            /** @description The provider key of the store to copy into, such as `qdrant`; its plugin must be enabled. */
            target: string;
        };
        /** @description A maintenance operation started; follow it at `/rag/v1/operations/{operationId}`. */
        SearchOperationAccepted: {
            /**
             * Format: uuid
             * @description The operation.
             */
            operationId: string;
        };
        /** @description Builds the search index again from the stage results and the embedding cache, every dataset or those named. */
        SearchRebuildRequest: {
            /** @description The datasets; none for every dataset of every workspace. */
            datasetIds?: null | unknown[];
        };
        /** @description A request of `tools/search-keyword-chunks` and `tools/search-semantic-chunks`. */
        SearchToolRequest: {
            /** @description The datasets searched. */
            datasets: unknown[];
            /** @description One to five queries. */
            queries: null | string[];
            /** @description Only these documents of the datasets. */
            documents?: null | unknown[];
        };
        /** @description Compares the search store the hosts use with another, dataset by dataset. */
        SearchVerificationRequest: {
            /** @description The provider key of the store to compare with. */
            target: string;
            /**
             * Format: int32
             * @description How many records of each dataset are read back from the other store and compared.
             * @default 3
             */
            samples: number | string;
        };
        /** @description A request to make a version the current one. */
        SetCurrentRequest: {
            /**
             * Format: int32
             * @description The version's number.
             */
            version: number | string;
        };
        /** @description A dataset's ordered ingestion template pins to set (L10, section 2). */
        SetDatasetTemplatesRequest: {
            /** @description Template references, in the order they are tried; the last must have no `match`. */
            templates: string[];
        };
        /** @description The limits of one quota of a workspace; both null to go back to the platform's defaults. */
        SetQuotaRequest: {
            /**
             * Format: int64
             * @description Where a warning is given; null for the default share of the hard limit.
             */
            softLimit: null | number | string;
            /**
             * Format: int64
             * @description Where new work is refused; null for none.
             */
            hardLimit: null | number | string;
        };
        /** @description A workspace's own retention period for a category; null goes back to the platform's. */
        SetRetentionRequest: {
            /**
             * Format: int32
             * @description The period in the category's unit, or null.
             */
            value: null | number | string;
        };
        /** @description A new value for a setting. */
        SetSettingRequest: {
            /** @description The value, as JSON (a number, a string, a boolean…). */
            value: unknown;
        };
        /**
         * @description A tenant's own limits, as `PUT /admin/tenants/{tenant}/limits` replaces them: a kind given is stored as the
         *     tenant's limit; a kind left out has no row, so the defaults apply to it.
         */
        SetTenantLimitsRequest: {
            /**
             * Format: int64
             * @description The documents of its datasets.
             */
            documents?: null | number | string;
            /**
             * Format: int64
             * @description The bytes of its stored content.
             */
            storageBytes?: null | number | string;
            /**
             * Format: int64
             * @description The chunks of its documents' active generations.
             */
            chunks?: null | number | string;
            /**
             * Format: int64
             * @description The ingestion runs queued or running at once.
             */
            concurrentIngestion?: null | number | string;
            /**
             * Format: int64
             * @description Its datasets.
             */
            datasets?: null | number | string;
            /**
             * Format: int64
             * @description Its memories.
             */
            memories?: null | number | string;
        };
        /** @description A setting as the administration endpoints show it: an entry of the runtime settings catalogue (FR-ADM-003). */
        SettingResponse: {
            /** @description The setting's name. */
            name: string;
            /** @description What it governs. */
            description: string;
            /** @description Where it may be set: `platform`, `workspace` or `both`. */
            scope: string;
            /** @description The default value, as JSON text. */
            default: string;
            /** @description The platform's value, as JSON text, when one is set. */
            value: null | string;
            /** @description What it belongs to: the part of its name before the first dot, such as `ratelimit`. */
            group: string;
            /** @description The kind of value: `integer`, `boolean`, `string` or `json`. */
            type: string;
            /** @description The values a text setting may take, when it is one of a few. */
            choices: null | string[];
        };
        /** @description A file of a skill version. */
        SkillFileDto: {
            /** @description Its path in the skill. */
            path: string;
            /** @description `skill` for `SKILL.md`, `script` under `scripts/`, `resource` otherwise. */
            role: string;
            /**
             * Format: int64
             * @description Its size.
             */
            sizeBytes: number | string;
            /**
             * Format: int32
             * @description Its tokens, for a text file.
             */
            tokens: null | number | string;
        };
        /** @description The list of skills. */
        SkillListResponse: {
            /** @description The skills. */
            items: components["schemas"]["SkillSummaryResponse"][];
        };
        /** @description The prompt a skill version gives (L06, section 5.3): its instructions, then the text resources they name that fit. */
        SkillPrompt: {
            /** @description The prompt. */
            prompt: string;
            /** @description The skill's name. */
            name: string;
            /** @description The version. */
            version: string;
            /** @description The resources included, in order of first mention. */
            included: string[];
            /** @description The resources named but left out, each with why. */
            omitted: string[];
            /** @description Whether the instructions alone exceed the budget. */
            overBudget: boolean;
        };
        /** @description A skill as a list shows it (L10, section 3). */
        SkillSummaryResponse: {
            /** @description Its name; a built-in skill's starts with `builtin/`. */
            name: string;
            /** @description Its description. */
            description: string;
            /** @description Its latest version, `sha256:…`. */
            latestVersion: string;
            /** @description The latest version's label, if it has one. */
            label: null | string;
            /** @description Whether the latest version has scripts. */
            hasScripts: boolean;
            /** @description Whether it ships with Prism-RAG. */
            builtin: boolean;
        };
        /** @description A skill version: what putting it gave, or what reading it gives. */
        SkillVersionResponse: {
            /** @description The skill's name. */
            name: string;
            /** @description The version, `sha256:…`. */
            version: string;
            /** @description Whether putting it made a new version; false when the same files were there already. */
            created: boolean;
            /** @description Its label. */
            label: null | string;
            /** @description The front matter of its `SKILL.md`. */
            frontMatter: {
                [key: string]: string;
            };
            /**
             * Format: int32
             * @description The tokens of its instructions.
             */
            instructionsTokens: number | string;
            /** @description Its files. */
            files: components["schemas"]["SkillFileDto"][];
        };
        /** @description A source an answer cites. */
        SourceRef: {
            /**
             * Format: int32
             * @description Its number.
             */
            id: number | string;
            /** @description Where it comes from: `corpus` or the kind of a tool's result. */
            kind: string;
            /** @description The chunk. */
            chunkId: null | string;
            /** @description The chunk's document. */
            document: string;
            /** @description The document's name. */
            documentName: null | string;
            /** @description The chunk's dataset. */
            dataset: string;
            /** @description The pages. */
            pages: (number | string)[];
            /** @description Where on the pages (JSON). */
            positions: unknown;
            /**
             * Format: double
             * @description Its relevance when it was retrieved.
             */
            score: null | number | string;
            /**
             * Format: uri
             * @description Where it came from.
             */
            sourceUrl: null | string;
            /** @description The passage as the model was given it, which a reader sees beside the citation (FR-CHAT-007). */
            text: null | string;
            /** @description The passage's signed handle, for a passage retrieval gave. */
            ref?: null | string;
        };
        /**
         * @description Copies every blob of the store the hosts use into another (WP-9.6, `prism-rag admin storage migrate`), each read back
         *     and verified by its hash; a migration started again skips what the target holds already.
         */
        StorageMigrationRequest: {
            /** @description The provider key of the store to copy into, such as `s3`; its plugin must be enabled. */
            target: string;
            tenantId?: null | components["schemas"]["TenantId"];
        };
        /** @description A retrieval strategy as templates see it (L08, section 2). */
        StrategyInfo: {
            /** @description Its identifier, such as `hybrid`. */
            id: string;
            /** @description The JSON Schema of its own section of a retrieval template, under its identifier. */
            sectionSchema: unknown;
            /** @description What the datasets must have: `compiled-graph`, `communities`, `row-projection`. */
            requires: string[];
            /** @description Why it cannot run on this host, or null when it can. */
            unavailable: null | string;
        };
        /** @description A section of a document's compiled outline. */
        StructureSection: {
            /** @description Its title. */
            title: string;
            /**
             * Format: int32
             * @description Its depth, 0 for the document.
             */
            level: number | string;
            /** @description Its page range, such as `3-7`; null when unknown. */
            pages: null | string;
            /** @description The chunks beneath it, in reading order. */
            chunkIds: string[];
        };
        /** @description A section of a document's compiled outline. */
        StructureSectionDto: {
            /** @description Its title. */
            title: string;
            /**
             * Format: int32
             * @description Its depth, 0 for the document.
             */
            level: number | string;
            /** @description Its page range. */
            pages: null | string;
            /**
             * Format: int32
             * @description How many chunks it holds.
             */
            chunks: number | string;
        };
        /** @description A request of `tools/navigate-structure`. */
        StructureToolRequest: {
            /** @description The datasets the document is in. */
            datasets: unknown[];
            /** @description The document. */
            document: string;
            /** @description What to look for; null for the whole outline. */
            query?: null | string;
        };
        /** @description What a sync did to the link's documents. */
        SyncCounters: {
            /**
             * Format: int32
             * @description Items that became new documents.
             */
            added: number | string;
            /**
             * Format: int32
             * @description Items whose documents were given new content.
             */
            updated: number | string;
            /**
             * Format: int32
             * @description Items whose documents were removed.
             */
            removed: number | string;
            /**
             * Format: int32
             * @description Items unchanged since the last sync, which were not fetched.
             */
            skipped: number | string;
            /**
             * Format: int32
             * @description Items that could not be brought in.
             */
            failed: number | string;
            /**
             * Format: int32
             * @description Items whose documents were given a new access list from the source's permissions, without being fetched (FR-CON-011).
             * @default 0
             */
            permissions: number | string;
            /**
             * Format: int32
             * @description How many of the source principals the run gave documents map to no one, and so grant nobody (C6.3).
             */
            unmapped?: number | string;
        };
        /** @description A sync, prune or rebuild that was asked for. */
        SyncRequestedResponse: {
            /**
             * Format: uuid
             * @description The link.
             */
            link: string;
            /** @description What was asked for. */
            kind: string;
            /** @description Whether a job was queued; false when one waits already. */
            queued: boolean;
        };
        /** @description A run of a link (FR-CON-007). */
        SyncRunDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /**
             * Format: uuid
             * @description Its link.
             */
            link: string;
            /** @description `sync`, `prune` or `rebuild`. */
            kind: string;
            /** @description `running`, `succeeded`, `failed` or `throttled`. */
            status: string;
            /** @description What it did. */
            counters: components["schemas"]["SyncCounters"];
            /**
             * Format: date-time
             * @description When it started.
             */
            startedAt: string;
            /**
             * Format: date-time
             * @description When it finished.
             */
            finishedAt?: null | string;
            /** @description Why it failed, or why it waits. */
            error?: null | string;
        };
        SystemInfo: {
            product: string;
            version: string;
            environment: string;
            roles: string[];
            plugins: components["schemas"]["PluginInfo"][];
            telemetry: components["schemas"]["TelemetryInfo"];
        };
        SystemStatusResponse: {
            /** Format: date-time */
            at: string;
            state: string;
            dependencies: components["schemas"]["DependencyStatus"][];
            hosts: components["schemas"]["HostStatus"][];
            queues: components["schemas"]["QueueStatus"][];
            active: components["schemas"]["ActiveWorkStatus"][];
            providers: components["schemas"]["ProviderHealthResponse"][];
        };
        /** @description How many chunks a change of a tag set touched. */
        TagChangeResponse: {
            /**
             * Format: int64
             * @description The chunks changed.
             */
            chunks: number | string;
        };
        /** @description A tag of a tag set with the number of chunks that carry it. */
        TagCountDto: {
            /** @description The tag. */
            tag: string;
            /**
             * Format: int64
             * @description How many chunks of the tag source and of the datasets that use it carry it.
             */
            count: number | string;
        };
        /** @description Whether a dataset is a tag source (FR-DS-010). */
        TagSourceRequest: {
            /** @description True to designate it. */
            enabled: boolean;
        };
        TelemetryInfo: {
            exporting: boolean;
            serviceName: string;
        };
        /** @description A built-in template, as the template catalogue describes it beside the template selector (FR-CHUNK-011). */
        TemplateCatalogItem: {
            /** @description The template's id, as a dataset's parsing mode names it. */
            id: string;
            /** @description Its name for people. */
            displayName: string;
            /** @description What it does with a document. */
            description: string;
            /** @description The formats it suits, as file extensions. */
            formats: string[];
            /** @description A document it suits, and what becomes of it. */
            example: string;
        };
        /** @description A template as a group holds it. */
        TemplateDto: {
            /** @description The kind of artifact. */
            kind: string;
            /** @description The rules of every extraction call. */
            globalRules: null | string;
            /** @description The compiler's settings. */
            settings: unknown;
        };
        /** @description A fault in a template (L04, section 5). */
        TemplateFinding: {
            /** @description The rule's code, `TPL-nnn`. */
            code: string;
            /** @description A JSON Pointer into the document as the author wrote it. */
            pointer: string;
            /** @description What is wrong, for a person. */
            message: string;
            /** @description How much it matters; an error unless said otherwise. */
            severity?: components["schemas"]["FindingSeverity"];
            /** @description How to fix it, when there is one way. */
            fix?: null | string;
        };
        /** @description A template group (FR-KC-001), which a pipeline's Compiler stage names. */
        TemplateGroupDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /** @description Its name. */
            name: string;
            /** @description What it is for. */
            description: null | string;
            /** @description `private` or `workspace`. */
            sharingScope: string;
            /** @description Its templates. */
            templates: components["schemas"]["TemplateDto"][];
            /** @description Its creator. */
            ownerSubject: string;
            /**
             * Format: date-time
             * @description When it was created.
             */
            createdAt: string;
            /**
             * Format: date-time
             * @description When it last changed.
             */
            updatedAt: string;
        };
        /** @description A template group to create, or its settings to replace (FR-KC-001). */
        TemplateGroupRequest: {
            /** @description Its name, at most 128 characters. */
            name: string;
            /** @description What it is for, at most 2,000 characters. */
            description?: null | string;
            /** @description `private`, the default, or `workspace`. */
            sharingScope?: null | string;
            /** @description Its templates, at most one of each kind. */
            templates?: null | components["schemas"]["TemplateRequest"][];
        };
        /** @description The template kinds with their JSON Schemas, and the built-in templates (GET /catalog/templates). */
        TemplateKindsCatalogue: {
            /** @description The format version this engine writes. */
            formatVersion: string;
            /** @description Each kind and its schema. */
            kinds: components["schemas"]["TemplateKindSchema"][];
            /** @description The built-in templates. */
            builtIn: components["schemas"]["TemplateSummaryResponse"][];
        };
        /** @description A template kind and its JSON Schema. */
        TemplateKindSchema: {
            /** @description The kind's wire name. */
            kind: string;
            /** @description Its schema. */
            schema: unknown;
        };
        /** @description One template of a group: an artifact kind, the rules every extraction call is given, and the compiler's settings. */
        TemplateRequest: {
            /** @description The kind of artifact, one of ArtifactKinds. */
            kind: string;
            /** @description Free-text instructions given to every extraction call (FR-KC-003), at most 4,000 characters. */
            globalRules?: null | string;
            /** @description The compiler's settings, as its schema describes them. */
            settings?: unknown;
        };
        /** @description A template with its draft and its versions. */
        TemplateResponse: {
            /** @description The template's id. */
            id: string;
            /** @description Its kind's wire name. */
            kind: string;
            /** @description Its name. */
            name: string;
            /** @description Its description. */
            description: null | string;
            /** @description Its owner's subject. */
            owner: string;
            /** @description The draft, as the author wrote it. */
            draft: unknown;
            /** @description The draft's hash, to send back with the next save. */
            draftHash: null | string;
            /**
             * Format: date-time
             * @description When the draft was last saved.
             */
            draftUpdatedAt: null | string;
            /**
             * Format: int32
             * @description The latest version's number.
             */
            latestVersion: null | number | string;
            /**
             * Format: int32
             * @description The current version's number.
             */
            currentVersion: null | number | string;
            /** @description Its versions, newest first. */
            versions: components["schemas"]["TemplateVersionSummary"][];
        };
        /** @description A template as a list shows it. */
        TemplateSummaryResponse: {
            /** @description The template's id. */
            id: string;
            /** @description Its kind's wire name. */
            kind: string;
            /** @description Its name; a built-in template's starts with `builtin/`. */
            name: string;
            /** @description Its description. */
            description: null | string;
            /**
             * Format: int32
             * @description The number of its latest published version.
             */
            latestVersion: null | number | string;
            /**
             * Format: int32
             * @description The number a reference without a version resolves to.
             */
            currentVersion: null | number | string;
            /** @description Whether it has a draft. */
            hasDraft: boolean;
            /** @description Its owner's subject. */
            owner: string;
            /**
             * Format: date-time
             * @description When it last changed.
             */
            updatedAt: string;
        };
        /** @description A test of a template (`POST /templates:test`). */
        TemplateTestRequest: {
            /** @description The template. */
            template: components["schemas"]["TemplateTestTarget"];
            /** @description What it runs on. */
            sample: components["schemas"]["TemplateTestSample"];
            /** @description The last stage to run, such as `chunk` or `extract`; all of them when left out. */
            stopAfter?: null | string;
            /** @description The results to return: `blocks`, `chunks`, `items`, `prompts`, `trace`. */
            include?: string[];
            /** @description The datasets a retrieval template's test searches, by identifier, when the template names none. */
            datasets?: null | string[];
        };
        /** @description What a test gave (L10, section 2). */
        TemplateTestResponse: {
            /** @description The template's name. */
            template: string;
            /** @description Its identity, `sha256:…`. */
            identity: string;
            /** @description Its stages, in order. */
            stages: components["schemas"]["TemplateTestStage"][];
            /** @description Its model use. */
            usage: components["schemas"]["TemplateTestUsage"];
        };
        /**
         * @description What a test runs on: a text, or a file's content in base64 with its name and media type; for a retrieval template, the
         *     text is the question. A stored document or an uploaded blob is refused for now (the samples of L04, section 8, that
         *     read a dataset come with C5.10).
         */
        TemplateTestSample: {
            /** @description A text, tested as a plain-text file. */
            text?: null | string;
            /** @description A file's content, in base64. */
            content?: null | string;
            /** @description The file's name. */
            fileName?: null | string;
            /** @description The file's media type. */
            mediaType?: null | string;
            /** @description A stored document's identifier (not yet supported). */
            document?: null | string;
            /** @description An uploaded blob's hash (not yet supported). */
            blob?: null | string;
        };
        /** @description A stage of a test: how it ended, how long it took, what it counted and warned of, and its result. */
        TemplateTestStage: {
            /** @description The stage's name. */
            stage: string;
            /** @description `succeeded`, `failed` or `skipped`. */
            status: string;
            /**
             * Format: int64
             * @description How long it took.
             */
            durationMs: number | string;
            /** @description What it counted. */
            counters?: {
                [key: string]: number | string;
            };
            /** @description What it warned of. */
            warnings?: components["schemas"]["TemplateTestWarning"][];
            /** @description The results the request included, each list cut to int TemplateTestLimits.Items. */
            result?: unknown;
            /** @description Whether a list of the result was cut. */
            truncated?: boolean;
            /** @description Why it failed. */
            message?: null | string;
        };
        /** @description The template a test runs (L04, section 8): a stored one by reference, or an unsaved document. */
        TemplateTestTarget: {
            /** @description A reference, such as `supplier-contracts`, `supplier-contracts@3` or `builtin/general@1`. */
            reference?: null | string;
            /** @description The kind of the referenced template; a document names its own. */
            kind?: null | string;
            /** @description An unsaved document, which is validated and resolved as publishing would. */
            document?: unknown;
            /** @description The name an unsaved document will be published under, which its model use is recorded under. */
            name?: null | string;
        };
        /** @description The model use of a test. */
        TemplateTestUsage: {
            /**
             * Format: int64
             * @description The tokens the model read.
             */
            inputTokens: number | string;
            /**
             * Format: int64
             * @description The tokens it wrote.
             */
            outputTokens: number | string;
        };
        /** @description Something a stage of a test met that did not stop it. */
        TemplateTestWarning: {
            /** @description Its code. */
            code: string;
            /** @description What happened. */
            message: string;
        };
        /** @description What pins a template's versions (L04, section 6). */
        TemplateUsageResponse: {
            /** @description For each version that something pins, what does. */
            versions: components["schemas"]["TemplateVersionUsage"][];
        };
        /** @description A published version. */
        TemplateVersionResponse: {
            /** @description The version's id, which a pin stores. */
            id: string;
            /** @description The template's kind. */
            kind: string;
            /** @description The template's name. */
            name: string;
            /**
             * Format: int32
             * @description Its number.
             */
            version: number | string;
            /** @description Its identity, `sha256:…`. */
            identity: string;
            /** @description `published` or `retired`. */
            state: string;
            /** @description The resolved document, or the author's form with `?form=source`. */
            document: unknown;
            /** @description What it pinned. */
            refs: unknown;
            /** @description The publisher's notes. */
            notes: null | string;
            /** @description Who published it. */
            publishedBy: string;
            /**
             * Format: date-time
             * @description When.
             */
            publishedAt: string;
            /**
             * Format: date-time
             * @description When it was retired, if it was.
             */
            retiredAt: null | string;
        };
        /** @description A version as the template's page lists it. */
        TemplateVersionSummary: {
            /**
             * Format: int32
             * @description Its number.
             */
            number: number | string;
            /** @description Its identity, `sha256:…`. */
            identity: string;
            /** @description `published` or `retired`. */
            state: string;
            /**
             * Format: date-time
             * @description When it was published.
             */
            publishedAt: string;
        };
        /** @description What pins one version. */
        TemplateVersionUsage: {
            /**
             * Format: int32
             * @description The version's number.
             */
            version: number | string;
            /** @description Other templates' versions whose references pinned it, as `kind/name@n`. */
            templates: string[];
            /** @description Datasets that pin it. */
            datasets: string[];
            /**
             * Format: int64
             * @description How many documents were ingested with it.
             */
            documents: number | string;
        };
        /** @description A tenant's export as it is followed: its operation and, once done, its download. */
        TenantExportResponse: {
            /**
             * Format: uuid
             * @description The operation to follow at `/rag/v1/operations/{id}`.
             */
            operationId: string;
            /** @description `running`, `succeeded`, `failed` or `expired`. */
            status: string;
            /** @description The path of the API the archive is downloaded from until it expires; null before it is ready and after. */
            downloadPath: null | string;
            /**
             * Format: date-time
             * @description When the download stops working.
             */
            expiresAt: null | string;
            /**
             * Format: int64
             * @description The archive's size, once ready.
             */
            sizeBytes: null | number | string;
            /** @description The items each section holds, once ready. */
            sections: null | {
                [key: string]: number | string;
            };
            /**
             * Format: date-time
             * @description When it was asked for.
             */
            createdAt: string;
        };
        /**
         * @description A tenant (L01, section 1; C6.1): an opaque string the host chooses, 1 to 64 characters of `[A-Za-z0-9._-]`, compared
         *     ordinally. Prism-RAG gives no meaning to its content and never parses it. It replaces the workspace's Guid: a tenant
         *     that was a workspace is that Guid's text, as the migration writes it.
         */
        TenantId: unknown;
        /** @description The limits of a tenant, with what it uses of each. */
        TenantQuotasResponse: {
            /** @description The tenant. */
            tenant: components["schemas"]["TenantId"];
            /** @description One per kind. */
            quotas: components["schemas"]["QuotaResponse"][];
        };
        /** @description A tenant as an operator sees it. */
        TenantResponse: {
            /** @description The tenant. */
            tenant: string;
            /** @description Its name, if an operator gave one. */
            displayName: null | string;
            /** @description Its state. */
            state: string;
            /**
             * Format: date-time
             * @description When an operator last changed it; none for a tenant the deployment keeps nothing of.
             */
            updatedAt: null | string;
            /** @description The tenant's own domains: a source item shared with one of them is open to every reader of its dataset (C6.3). */
            ownDomains?: string[];
        };
        /** @description A claim of a document's structure. */
        ToolClaim: {
            /** @description The statement. */
            statement: string;
            /** @description The verbatim quote it rests on. */
            quote: string;
            /** @description Its chunk. */
            chunkId: string;
            /** @description Its chunk's handle. */
            ref: null | string;
        };
        /** @description The documents a tool found. */
        ToolDocuments: {
            /** @description The documents. */
            items: components["schemas"]["DocumentMatch"][];
        };
        /** @description The documents a navigation found. */
        ToolNavigation: {
            /** @description The documents with their outlines. */
            items: components["schemas"]["NavigatedDocument"][];
        };
        /** @description A passage a tool gives, with its handle to cite or read it again. */
        ToolPassage: {
            /** @description The passage's signed handle. */
            ref: null | string;
            /** @description The chunk. */
            chunkId: string;
            /** @description Its document. */
            document: string;
            /** @description Its document's name. */
            documentName: string;
            /** @description Its dataset. */
            dataset: string;
            /** @description The pages it is on. */
            pages: (number | string)[];
            /**
             * Format: int32
             * @description Its place in its document's reading order.
             */
            ordinal?: null | number | string;
            /** @description A snippet around what matched, for a search. */
            snippet?: null | string;
            /** @description Its whole text, for a read. */
            text?: null | string;
            /**
             * Format: double
             * @description Its relevance to the queries, for a ranked search.
             */
            score?: null | number | string;
        };
        /** @description The passages a tool found. */
        ToolPassages: {
            /** @description The passages. */
            items: components["schemas"]["ToolPassage"][];
            /**
             * Format: int32
             * @description For `read-chunks`, the chunks of the document in all.
             */
            documentChunksTotal?: null | number | string;
        };
        /** @description A document's outline and the claims that match, each claim with its passage's handle. */
        ToolStructure: {
            /** @description The outline. */
            outline: components["schemas"]["StructureSection"][];
            /** @description The claims. */
            claims: components["schemas"]["ToolClaim"][];
        };
        /** @description A sentence the answer check removed, with why. */
        UnsupportedSentence: {
            /** @description The sentence. */
            text: string;
            /** @description Why: `unsupported` or `partly supported`. */
            reason: string;
        };
        /** @description A person's edit of an artifact (FR-KC-023): a field left out is kept. */
        UpdateArtifactRequest: {
            /** @description A new title. */
            title?: null | string;
            /** @description A new body. */
            body?: null | string;
        };
        /** @description A change to a chunk (FR-CHK-003, 005); a field left out is kept. */
        UpdateChunkRequest: {
            /** @description Its new text. */
            text?: null | string;
            /** @description Its keywords, in place of those it has. */
            keywords?: null | string[];
            /** @description Its questions, in place of those it has. */
            questions?: null | string[];
            /** @description Its tags, in place of those it has. */
            tags?: null | string[];
            /** @description Whether retrieval uses it. */
            available?: null | boolean;
        };
        /** @description A change to a dataset; a field left out is kept. */
        UpdateDatasetRequest: {
            /** @description A new name. */
            name?: null | string;
            /** @description A new description. */
            description?: null | string;
            /** @description A new primary language. */
            language?: null | string;
            /** @description A new sharing scope, which only its owner, or the workspace's owners and admins, may set. */
            sharingScope?: null | string;
            /** @description A new embedding model, which only a dataset without chunks may take. */
            embeddingModel?: null | string;
            /**
             * Format: int32
             * @description A new retrieval priority.
             */
            priority?: null | number | string;
            /** @description A new built-in template; its defaults replace the settings not given with it. */
            template?: null | string;
            parser?: null | components["schemas"]["ParserSettings"];
            chunker?: null | components["schemas"]["ChunkerSettings"];
            indexer?: null | components["schemas"]["IndexerSettings"];
            enrichment?: null | components["schemas"]["EnrichmentSettings"];
        };
        /** @description A change to a document; a field left out is kept. */
        UpdateDocumentRequest: {
            /** @description A new name. */
            name?: null | string;
            /** @description Whether retrieval uses it (FR-ING-007). */
            enabled?: null | boolean;
            overrides?: null | components["schemas"]["ParserSettings"];
        };
        /** @description A person's edit of an item: a field left out is kept. */
        UpdateMemoryItemRequest: {
            /** @description What it says now. */
            content?: null | string;
            /** @description True to forget it, false to recall it again. */
            forgotten?: null | boolean;
        };
        /** @description A change of a tenant: its name, its state, or both. */
        UpdateTenantRequest: {
            /** @description Its name; unchanged when not given. */
            displayName?: null | string;
            /** @description `active` or `suspended`; unchanged when not given. */
            state?: null | string;
            /** @description The tenant's own domains, such as `example.org`, replacing those it had; unchanged when not given. */
            ownDomains?: null | string[];
        };
        /** @description A part that was received. */
        UploadPart: {
            /**
             * Format: int32
             * @description Its number, from 1.
             */
            number: number | string;
            /**
             * Format: int64
             * @description Its size in bytes.
             */
            size: number | string;
        };
        /** @description An upload session: its parts so far and when it expires. */
        UploadSessionDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /** @description The dataset the file goes to. */
            datasetId: string;
            /** @description The file's name. */
            fileName: string;
            /**
             * Format: int64
             * @description The largest part the deployment accepts.
             */
            maxPartBytes: number | string;
            /** @description The parts received, by number. */
            parts: components["schemas"]["UploadPart"][];
            /**
             * Format: date-time
             * @description When the session and its parts are removed unless it is completed.
             */
            expiresAt: string;
        };
        /** @description What forgetting a user removed (L10, section 5; C6.4): by memory, the memories where nothing was found left out. */
        UserForgetReport: {
            /** @description The memories that held something of the user. */
            memories: components["schemas"]["MemoryForgetCount"][];
            /** @description The totals. */
            total: components["schemas"]["MemoryForgetTotal"];
        };
        /** @description A document to validate without saving it (L10, section 2). */
        ValidateTemplateRequest: {
            /** @description The document. */
            document: unknown;
            /** @description `draft` or `publish`; publish when absent. */
            stage?: null | string;
        };
        /** @description What validating a document found. */
        ValidateTemplateResponse: {
            /** @description The findings. */
            findings: components["schemas"]["TemplateFinding"][];
            /** @description Its identity, `sha256:…`, when it has no error. */
            identity: null | string;
            /** @description The resolved document, when it could be resolved. */
            resolved: unknown;
        };
        /** @description A request to retire or restore a version. */
        VersionStateRequest: {
            /**
             * Format: int32
             * @description The version's number.
             */
            version: number | string;
        };
        /** @description Vision enhancement (FR-PARSE-030): a vision model describes each figure, and each table when asked, and the description joins the chunk's text. */
        VisionSettings: {
            /** @description Whether it runs. */
            enabled: boolean;
            /** @description The vision model (`model@instance@provider`); the workspace's default vision model when not given. */
            model?: null | string;
            /** @description What the model is asked; the platform's prompt when not given. */
            prompt?: null | string;
            /**
             * @description Whether tables are described too.
             * @default false
             */
            tables: boolean;
        };
        /** @description A delivery of an event to a subscription, and how it went. */
        WebhookDeliveryDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /**
             * Format: uuid
             * @description The subscription.
             */
            subscription: string;
            /** @description The event's id, the same for every subscription and every attempt. */
            eventId: string;
            /** @description The event's type. */
            eventType: string;
            /** @description `pending`, `succeeded` or `failed`. */
            status: string;
            /**
             * Format: int32
             * @description How many attempts were made.
             */
            attempts: number | string;
            /**
             * Format: date-time
             * @description When the event was delivered first.
             */
            createdAt: string;
            /**
             * Format: int32
             * @description The HTTP status of the last attempt, if it was answered.
             */
            lastStatusCode?: null | number | string;
            /** @description Why the last attempt failed, if it did. */
            lastError?: null | string;
            /**
             * Format: date-time
             * @description When the next attempt is made, while it is pending.
             */
            nextAttemptAt?: null | string;
            /**
             * Format: date-time
             * @description When it succeeded.
             */
            deliveredAt?: null | string;
        };
        /** @description A subscription; its signing secret is shown once, when it is made. */
        WebhookSubscriptionDto: {
            /**
             * Format: uuid
             * @description Its id.
             */
            id: string;
            /** @description Its name. */
            name: string;
            /** @description Where deliveries go. */
            address: string;
            /** @description The events it receives. */
            events: string[];
            /** @description Whether deliveries are made. */
            enabled: boolean;
            /**
             * Format: date-time
             * @description When it was made.
             */
            createdAt: string;
            /**
             * Format: date-time
             * @description When it last changed.
             */
            updatedAt: string;
        };
        /** @description A new subscription, or a change to one. */
        WebhookSubscriptionRequest: {
            /** @description Its name, at most 128 characters. */
            name: string;
            /** @description The address deliveries are posted to: an `https` address, or `http` where the deployment allows it. */
            address: string;
            /** @description The events it receives, among IReadOnlyList&lt;string&gt; WebhookEventTypes.All. */
            events: string[];
            /** @description Whether deliveries are made; on when left out. */
            enabled?: null | boolean;
        };
        /** @description The caller as Prism-RAG sees it (`GET /whoami`; L10, section 5). */
        WhoAmIResponse: {
            /** @description The tenant the credential acts in. */
            tenant: string;
            /** @description `user`, `app`, `key` or `service`. */
            kind: string;
            /** @description The subject, as the credential names it; for a key, the subject that made it. */
            subject: string;
            /** @description The groups the credential names. */
            groups: string[];
            /** @description The tenant-wide permissions held, in the suite form `rag.&lt;resource&gt;.&lt;action&gt;`. */
            permissions: string[];
            /** @description The datasets a key is limited to; null for every dataset. */
            datasetScope: null | string[];
        };
        /** @description Messages to write to a memory. */
        WriteMemoryRequest: {
            /** @description The messages, in the order they were said. */
            messages: components["schemas"]["MemoryMessageInput"][];
        };
    };
    responses: never;
    parameters: never;
    requestBodies: never;
    headers: never;
    pathItems: never;
}
export type $defs = Record<string, never>;
export interface operations {
    WhoAmI: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["WhoAmIResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListApiKeys: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ApiKeyResponse"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateApiKey: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateApiKeyRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreatedApiKeyResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RevokeApiKey: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                keyId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    PutGrant: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["GrantRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ResourceGrantDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteGrant: {
        parameters: {
            query?: {
                resourceKind?: string;
                resourceId?: string;
                principal?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDatasetGrants: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ResourceGrantDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GrantDataset: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ResourceGrantRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ResourceGrantDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RevokeDatasetGrant: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                grantId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListMemoryGrants: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ResourceGrantDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GrantMemory: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ResourceGrantRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ResourceGrantDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RevokeMemoryGrant: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                grantId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetSystemInfo: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SystemInfo"];
                };
            };
        };
    };
    GetProviderHealth: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ProviderHealthResponse"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetSystemStatus: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SystemStatusResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListPlugins: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PluginInventoryEntry"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDeadLetters: {
        parameters: {
            query?: {
                queue?: string;
                after?: string;
                limit?: number | string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DeadLetterPage"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RedriveDeadLetter: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                deadLetterId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DiscardDeadLetter: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                deadLetterId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RotateSecretKeys: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetOperation: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                operationId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["OperationResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListSettings: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SettingResponse"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SetSetting: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                name: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetSettingRequest"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ResetSetting: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                name: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListWebhookSubscriptions: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["WebhookSubscriptionDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateWebhookSubscription: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["WebhookSubscriptionRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreatedWebhookSubscriptionDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetWebhookSubscription: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                subscriptionId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["WebhookSubscriptionDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateWebhookSubscription: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                subscriptionId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["WebhookSubscriptionRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["WebhookSubscriptionDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteWebhookSubscription: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                subscriptionId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListWebhookDeliveries: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                subscriptionId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["WebhookDeliveryDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RedeliverWebhook: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                subscriptionId: string;
                deliveryId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["WebhookDeliveryDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetTenant: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TenantResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateTenant: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateTenantRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TenantResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    EraseTenant: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["OperationResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetTenantLimits: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TenantQuotasResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ReplaceTenantLimits: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetTenantLimitsRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TenantQuotasResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SetTenantLimit: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
                kind: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetQuotaRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TenantQuotasResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetTenantRetention: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RetentionSettingResponse"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SetTenantRetention: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
                category: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetRetentionRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RetentionSettingResponse"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ExportTenant: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TenantExportResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListTenantExports: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TenantExportResponse"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetTenantExport: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
                exportId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TenantExportResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DownloadTenantExport: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                tenant: string;
                exportId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CheckDeletion: {
        parameters: {
            query: {
                kind: string;
                id: string;
                tenant: string;
                dataset?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DeletionReportResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDatasets: {
        parameters: {
            query?: {
                search?: string;
                /** @description How many items a page holds, from 1 to 200; 50 when not given. */
                limit?: number;
                /** @description The cursor of the next page, as the previous page gave it; the first page when not given. */
                cursor?: string;
                /** @description The fields to order by, separated by commas, each with `-` before it for descending order. */
                sort?: string;
                /** @description Whether the page carries the number of items of the whole list. */
                includeTotal?: boolean;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PageOfDatasetDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateDataset: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateDatasetRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DatasetDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetDataset: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DatasetDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteDataset: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateDataset: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateDatasetRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DatasetDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SetTagSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TagSourceRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DatasetDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListTags: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TagCountDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RenameTag: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["RenameTagRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TagChangeResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    MergeTags: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["MergeTagsRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TagChangeResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteTag: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                tag: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TagChangeResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetDatasetStats: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DatasetStats"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDocuments: {
        parameters: {
            query?: {
                search?: string;
                status?: string;
                /** @description How many items a page holds, from 1 to 200; 50 when not given. */
                limit?: number;
                /** @description The cursor of the next page, as the previous page gave it; the first page when not given. */
                cursor?: string;
                /** @description The fields to order by, separated by commas, each with `-` before it for descending order. */
                sort?: string;
                /** @description Whether the page carries the number of items of the whole list. */
                includeTotal?: boolean;
            };
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PageOfDocumentDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UploadDocuments: {
        parameters: {
            query?: {
                autoParse?: boolean;
            };
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/octet-stream": string;
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DocumentDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    BatchDocuments: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["DocumentBatchRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DocumentBatchResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetDocument: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DocumentDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteDocument: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateDocument: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateDocumentRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DocumentDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListChunks: {
        parameters: {
            query?: {
                search?: string;
                available?: boolean;
                /** @description How many items a page holds, from 1 to 200; 50 when not given. */
                limit?: number;
                /** @description The cursor of the next page, as the previous page gave it; the first page when not given. */
                cursor?: string;
                /** @description The fields to order by, separated by commas, each with `-` before it for descending order. */
                sort?: string;
                /** @description Whether the page carries the number of items of the whole list. */
                includeTotal?: boolean;
            };
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PageOfChunkView"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    AddChunk: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AddChunkRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ChunkView"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    BatchChunks: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ChunkBatchRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ChunkBatchResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteChunk: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
                chunkId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateChunk: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
                chunkId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateChunkRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ChunkView"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetDatasetManualEdits: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ManualEditSummary"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetManualEdits: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ManualEditSummary"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetParsedDocument: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ParsedDocumentView"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetMetadata: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MetadataSummary"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateMetadata: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["MetadataUpdateRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MetadataUpdateResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    AddMetadataField: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["MetadataFieldDefinition"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MetadataFieldSummary"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteMetadataField: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                name: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateMetadataField: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                name: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["MetadataFieldUpdate"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MetadataSummary"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CheckEmbeddingModel: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["EmbeddingModelCheckRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EmbeddingCompatibility"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateUpload: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateUploadRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UploadSessionDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetUpload: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                uploadId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UploadSessionDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    AbortUpload: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                uploadId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    PutUploadPart: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                uploadId: string;
                number: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/octet-stream": string;
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UploadSessionDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CompleteUpload: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                uploadId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CompleteUploadRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DocumentDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetDocumentImage: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
                imageId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetDocumentThumbnail: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetDatasetTemplates: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DatasetTemplatesResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SetDatasetTemplates: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetDatasetTemplatesRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DatasetTemplatesResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DownloadDocument: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetDocumentById: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DocumentDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteDocumentById: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateDocumentById: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                documentId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateDocumentRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DocumentDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListParsers: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ParserCatalogItem"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListParsingModes: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateCatalogItem"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListQuarantinedUploads: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["QuarantinedUploadDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListFiles: {
        parameters: {
            query?: {
                folderId?: string;
                search?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["FolderContents"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UploadFiles: {
        parameters: {
            query?: {
                folderId?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/octet-stream": string;
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["FileDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetFile: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                fileId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["FileDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteFile: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                fileId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RenameFile: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                fileId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["RenameRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["FileDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DownloadFile: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                fileId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    PreviewFile: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                fileId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ImportUrl: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ImportUrlRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ImportUrlResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    MoveFiles: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["MoveItemsRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ItemBatchResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteFiles: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["DeleteItemsRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ItemBatchResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    LinkFiles: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["LinkFilesRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["LinkFilesResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateFolder: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateFolderRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["FolderDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteFolder: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                folderId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RenameFolder: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                folderId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["RenameRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["FolderDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ParseDocuments: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["IngestionDocumentsRequest"];
            };
        };
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["IngestionRunDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ReapplyDocuments: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ReapplyRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ReapplyResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CancelDocumentIngestion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["IngestionDocumentsRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["IngestionCancelResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RetryDocumentIngestion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["IngestionDocumentsRequest"];
            };
        };
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["IngestionRunDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDatasetIngestionRuns: {
        parameters: {
            query?: {
                status?: string;
                from?: string;
                to?: string;
                /** @description How many items a page holds, from 1 to 200; 50 when not given. */
                limit?: number;
                /** @description The cursor of the next page, as the previous page gave it; the first page when not given. */
                cursor?: string;
                /** @description The fields to order by, separated by commas, each with `-` before it for descending order. */
                sort?: string;
                /** @description Whether the page carries the number of items of the whole list. */
                includeTotal?: boolean;
            };
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PageOfIngestionRunDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    StreamDatasetProgress: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ReembedDataset: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ReembedRequest"];
            };
        };
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SearchOperationAccepted"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    MigrateSearchIndex: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SearchMigrationRequest"];
            };
        };
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SearchOperationAccepted"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    VerifySearchIndex: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SearchVerificationRequest"];
            };
        };
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SearchOperationAccepted"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RebuildSearchIndex: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SearchRebuildRequest"];
            };
        };
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SearchOperationAccepted"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    MigrateBlobStore: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["StorageMigrationRequest"];
            };
        };
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SearchOperationAccepted"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListIngestionRuns: {
        parameters: {
            query?: {
                status?: string;
                /** @description How many items a page holds, from 1 to 200; 50 when not given. */
                limit?: number;
                /** @description The cursor of the next page, as the previous page gave it; the first page when not given. */
                cursor?: string;
                /** @description The fields to order by, separated by commas, each with `-` before it for descending order. */
                sort?: string;
                /** @description Whether the page carries the number of items of the whole list. */
                includeTotal?: boolean;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PageOfIngestionRunDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetIngestionRun: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                runId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["IngestionRunDetailDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    Retrieve: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["RetrievalRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RetrievalResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    Answer: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AnswerHttpRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AnswerResponse"];
                    "text/event-stream": components["schemas"]["AnswerResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    AttributeCitations: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AttributionRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CitedAnswer"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ToolGrepChunks: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["GrepToolRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ToolPassages"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ToolSearchKeywordChunks: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SearchToolRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ToolPassages"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ToolSearchSemanticChunks: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SearchToolRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ToolPassages"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ToolReadChunks: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ReadChunksToolRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ToolPassages"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ToolSearchMetadata: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["MetadataToolRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ToolDocuments"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ToolNavigateTree: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["NavigateToolRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ToolNavigation"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ToolNavigateStructure: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["StructureToolRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ToolStructure"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ToolGraphNeighbours: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["GraphToolRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GraphContext"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListEvaluationSets: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EvaluationSetDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateEvaluationSet: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["EvaluationSetRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EvaluationSetDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetEvaluationSet: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                setId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EvaluationSetDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ReplaceEvaluationSet: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                setId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["EvaluationSetRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EvaluationSetDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteEvaluationSet: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                setId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListEvaluationRuns: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                setId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EvaluationRunDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RunEvaluationSet: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                setId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["EvaluationRunRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EvaluationRunDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetEvaluationRun: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                setId: string;
                runId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EvaluationRunDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CompareEvaluationRuns: {
        parameters: {
            query: {
                first: string;
                other: string;
            };
            header?: never;
            path: {
                datasetId: string;
                setId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EvaluationComparisonDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListSavedQueries: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SavedQueryDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SaveQuery: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SavedQueryRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SavedQueryDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteSavedQuery: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                queryId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CompareRetrievalSettings: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["RetrievalComparisonRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RetrievalComparisonDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListCompilationTemplateGroups: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateGroupDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateCompilationTemplateGroup: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TemplateGroupRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateGroupDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetCompilationTemplateGroup: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                groupId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateGroupDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateCompilationTemplateGroup: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                groupId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TemplateGroupRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateGroupDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteCompilationTemplateGroup: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                groupId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListBuiltinCompilationTemplates: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BuiltinTemplateDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetCompilationStatus: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CompilationStatusDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RegenerateArtifacts: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["RegenerateArtifactsRequest"];
            };
        };
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RegenerateArtifactsResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListArtifacts: {
        parameters: {
            query?: {
                kind?: string;
                document?: string;
                /** @description How many items a page holds, from 1 to 200; 50 when not given. */
                limit?: number;
                /** @description The cursor of the next page, as the previous page gave it; the first page when not given. */
                cursor?: string;
                /** @description The fields to order by, separated by commas, each with `-` before it for descending order. */
                sort?: string;
                /** @description Whether the page carries the number of items of the whole list. */
                includeTotal?: boolean;
            };
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PageOfArtifactDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListGraphEntities: {
        parameters: {
            query?: {
                q?: string;
                limit?: number | string;
            };
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GraphEntity"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListGraphNeighbours: {
        parameters: {
            query: {
                key: string;
                depth?: number | string;
                limit?: number | string;
            };
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GraphRelation"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListGraphCommunities: {
        parameters: {
            query?: {
                level?: number | string;
                limit?: number | string;
            };
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GraphCommunity"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetGraphCommunity: {
        parameters: {
            query: {
                key: string;
            };
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GraphCommunity"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetArtifactGraph: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ArtifactGraphDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetArtifact: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                artifactId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ArtifactDetailDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateArtifact: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                artifactId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateArtifactRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ArtifactDetailDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteArtifact: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                artifactId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetNavigation: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["NavigationNodeDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetNavigationChildren: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                nodeId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["NavigationNodeDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDatasetSkills: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["NavigationNodeDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetDocumentStructure: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DocumentStructureDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDocumentClaims: {
        parameters: {
            query?: {
                query?: string;
            };
            header?: never;
            path: {
                datasetId: string;
                documentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ClaimDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ForgetMemoryUser: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                subject: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UserForgetReport"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListMemories: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MemoryDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateMemory: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["MemoryRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MemoryDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetMemory: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                memoryId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MemoryDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateMemory: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                memoryId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["MemoryRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MemoryDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteMemory: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                memoryId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListMemoryMessages: {
        parameters: {
            query?: {
                /** @description How many items a page holds, from 1 to 200; 50 when not given. */
                limit?: number;
                /** @description The cursor of the next page, as the previous page gave it; the first page when not given. */
                cursor?: string;
                /** @description The fields to order by, separated by commas, each with `-` before it for descending order. */
                sort?: string;
                /** @description Whether the page carries the number of items of the whole list. */
                includeTotal?: boolean;
            };
            header?: never;
            path: {
                memoryId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PageOfMemoryMessageDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    WriteMemoryMessages: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                memoryId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["WriteMemoryRequest"];
            };
        };
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MemoryWriteReceipt"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListMemoryItems: {
        parameters: {
            query?: {
                type?: string;
                forgotten?: boolean;
                /** @description How many items a page holds, from 1 to 200; 50 when not given. */
                limit?: number;
                /** @description The cursor of the next page, as the previous page gave it; the first page when not given. */
                cursor?: string;
                /** @description The fields to order by, separated by commas, each with `-` before it for descending order. */
                sort?: string;
                /** @description Whether the page carries the number of items of the whole list. */
                includeTotal?: boolean;
            };
            header?: never;
            path: {
                memoryId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PageOfMemoryItemDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SearchMemoryItems: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                memoryId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["MemorySearchRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MemoryItemDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteMemoryItem: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                memoryId: string;
                itemId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateMemoryItem: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                memoryId: string;
                itemId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateMemoryItemRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MemoryItemDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ForgetMemoryItem: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                memoryId: string;
                itemId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MemoryItemDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetMemoryItemSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                memoryId: string;
                itemId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MemoryItemSourceDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListTemplates: {
        parameters: {
            query?: {
                kind?: string;
                search?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateSummaryResponse"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetTemplate: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                kind: string;
                name: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetBuiltInTemplate: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                kind: string;
                name: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetTemplateVersion: {
        parameters: {
            query?: {
                form?: string;
            };
            header?: never;
            path: {
                kind: string;
                name: string;
                number: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/yaml": string;
                    "application/json": components["schemas"]["TemplateVersionResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetBuiltInTemplateVersion: {
        parameters: {
            query?: {
                form?: string;
            };
            header?: never;
            path: {
                kind: string;
                name: string;
                number: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/yaml": string;
                    "application/json": components["schemas"]["TemplateVersionResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetTemplateUsage: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                kind: string;
                name: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateUsageResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SaveTemplateDraft: {
        parameters: {
            query?: {
                baseHash?: string;
            };
            header?: never;
            path: {
                kind: string;
                name: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SaveDraftRequest"];
                "application/yaml": components["schemas"]["SaveDraftRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DraftResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    PublishTemplate: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                kind: string;
                name: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["PublishRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PublishResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RetireTemplateVersion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                kind: string;
                name: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["VersionStateRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RestoreTemplateVersion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                kind: string;
                name: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["VersionStateRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SetCurrentTemplateVersion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                kind: string;
                name: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetCurrentRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ValidateTemplate: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ValidateTemplateRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ValidateTemplateResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ExportTemplates: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ExportTemplatesRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ImportTemplates: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/zip": string;
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ImportReport"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    TestTemplate: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TemplateTestRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateTestResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ApplyProfile: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ApplyProfileRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ProfileApplyResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unprocessable Entity */
            422: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListChunkers: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ChunkerCatalogItem"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListEnrichers: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EnricherCatalogItem"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListCompilers: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CompilerCatalogItem"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListTemplateKinds: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TemplateKindsCatalogue"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListFunctions: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["FunctionCatalogueItem"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListOntologies: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["OntologyCatalogueItem"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListStrategies: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["StrategyInfo"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListProfiles: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ProfileCatalogItem"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListCapabilities: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CapabilitiesCatalogue"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListSkills: {
        parameters: {
            query?: {
                q?: string;
                limit?: number | string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SkillListResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    PutSkillVersion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                name: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/zip": string;
                "multipart/form-data": string;
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SkillVersionResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetSkillVersion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                name: string;
                version: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SkillVersionResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetSkillFile: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                name: string;
                version: string;
                path: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetSkillPrompt: {
        parameters: {
            query?: {
                budget?: number | string;
            };
            header?: never;
            path: {
                name: string;
                version: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SkillPrompt"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetBuiltInSkillVersion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                name: string;
                version: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SkillVersionResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetBuiltInSkillFile: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                name: string;
                version: string;
                path: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetBuiltInSkillPrompt: {
        parameters: {
            query?: {
                budget?: number | string;
            };
            header?: never;
            path: {
                name: string;
                version: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SkillPrompt"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListConnectors: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ConnectorDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDataSources: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataSourceDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["DataSourceRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataSourceDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    GetDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataSourceDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["DataSourceRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataSourceDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    TestDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataSourceTestResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    PauseDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataSourceDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ResumeDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataSourceDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    StartDataSourceOAuth: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
            };
            cookie?: never;
        };
        requestBody?: {
            content: {
                "application/json": null | components["schemas"]["OAuthStartRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["OAuthStartResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDataSourceLinks: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["LinkDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateDataSourceLink: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["LinkRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["LinkDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    UpdateDataSourceLink: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
                linkId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["LinkRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["LinkDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    DeleteDataSourceLink: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
                linkId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SyncDataSourceLink: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
                linkId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SyncRequestedResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ResumeDataSourceLink: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
                linkId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SyncRequestedResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    RebuildDataSourceLink: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
                linkId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SyncRequestedResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    SyncPermissionsDataSourceLink: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
                linkId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SyncRequestedResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    PruneDataSourceLink: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
                linkId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SyncRequestedResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ConfirmDataSourceLinkPrune: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
                linkId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SyncRequestedResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDataSourceLinkRuns: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
                linkId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SyncRunDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDataSourceRuns: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SyncRunDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    TestNewDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["DataSourceRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataSourceTestResponse"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    ListDatasetDataSources: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["LinkDto"][];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CreateDatasetDataSourceLink: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                datasetId: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["DatasetLinkRequest"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["LinkDto"];
                };
            };
            /** @description Bad Request */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Unauthorized */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Forbidden */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
            /** @description Conflict */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["Problem"];
                };
            };
        };
    };
    CompleteDataSourceOAuth: {
        parameters: {
            query?: {
                code?: string;
                state?: string;
                error?: string;
            };
            header?: never;
            path: {
                connector: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Found */
            302: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
}
