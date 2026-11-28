using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using Intoner.Logging;
using Intoner.Objects.Preview.Assets;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Preview;

internal sealed class ThumbnailTextureUploader(
    ILogger logger,
    ITextureProvider textureProvider,
    PreviewAssetService assets)
{
    private readonly UploadBudget _uploadBudget = new();

    public void ApplyPendingTexture(
        PreviewCacheState.Asset state,
        PreviewRender.Request request,
        long now)
    {
        PreviewCacheState.Render renderState = state.ThumbnailRenderState;
        if (renderState.PendingTexture is not { } pendingTexture)
        {
            return;
        }

        if (pendingTexture.Request != request || PreviewCachePolicy.IsThumbnailWorkExpired(renderState.LastAccessAtMs, now)
         || state.GeometryEntry is not { } geometry || !CanPublish(geometry))
        {
            renderState.PendingTexture = null;
            return;
        }

        if (!_uploadBudget.TryConsume(now))
        {
            return;
        }

        try
        {
            var nextTexture = textureProvider.CreateFromRaw(
                RawImageSpecification.Rgba32(pendingTexture.Request.Width, pendingTexture.Request.Height),
                pendingTexture.Pixels,
                pendingTexture.TextureName);
            if (!CanPublish(geometry))
            {
                nextTexture.Dispose();
                return;
            }

            renderState.ReleaseTexture();
            renderState.Texture = nextTexture;
            renderState.TextureByteCount = pendingTexture.ByteCount;
            renderState.LastRenderedRequest = request;
            renderState.LastRenderSucceeded = true;
            renderState.NextAssetRetryAtMs = pendingTexture.NextAssetRetryAtMs;
            renderState.ClearFailure();
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(logger, LogLevel.Warning, ex, "Failed to create thumbnail preview texture");
            if (CanPublish(geometry))
            {
                PreviewCachePolicy.RecordRenderFailure(renderState, request, now, "Failed to create preview texture.");
            }
        }
        finally
        {
            renderState.PendingTexture = null;
        }
    }

    private bool CanPublish(PreviewAssetState.GeometryEntry geometry)
        => geometry.Models.Error is null && assets.IsCurrentGeometry(geometry);

    private sealed class UploadBudget
    {
        private static readonly TimeSpan BudgetWindow = TimeSpan.FromMilliseconds(16);

        private const int MaxUploadsPerWindow = 2;

        private readonly Lock _lock = new();

        private long _nextResetAtMs;
        private int _remainingUploads;

        public bool TryConsume(long now)
        {
            lock (_lock)
            {
                if (now >= _nextResetAtMs)
                {
                    _nextResetAtMs = now + (long)BudgetWindow.TotalMilliseconds;
                    _remainingUploads = MaxUploadsPerWindow;
                }

                if (_remainingUploads <= 0)
                {
                    return false;
                }

                _remainingUploads--;
                return true;
            }
        }
    }
}
