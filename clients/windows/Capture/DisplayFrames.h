#pragma once
// D3D11 Desktop Duplication for already-selected, unrotated Windows outputs.
// This only runs in the native video worker after the user starts sharing.
// Keep the WinRT capture path for cross-adapter, rotated, or unavailable outputs.
struct DisplayFrames {
    ComPtr<IDXGIOutputDuplication> stream;
    bool ready = false, pointer = false, refresh = false;
    bool open(ID3D11Device* device, HMONITOR monitor) {
        if (!monitor || GetEnvironmentVariableW(L"WINDIVE_USE_WGC", nullptr, 0)) return false;
        ComPtr<IDXGIDevice> dx; ComPtr<IDXGIAdapter> adapter;
        if (FAILED(device->QueryInterface(IID_PPV_ARGS(&dx))) || FAILED(dx->GetAdapter(&adapter))) return false;
        for (UINT n = 0; ; ++n) {
            ComPtr<IDXGIOutput> output; DXGI_OUTPUT_DESC desc{};
            if (FAILED(adapter->EnumOutputs(n, &output))) return false;
            if (FAILED(output->GetDesc(&desc)) || desc.Monitor != monitor) continue;
            if (!desc.AttachedToDesktop || desc.Rotation != DXGI_MODE_ROTATION_IDENTITY) return false;
            ComPtr<IDXGIOutput1> modern;
            if (FAILED(output.As(&modern))) return false;
            return SUCCEEDED(modern->DuplicateOutput(device, &stream));
        }
    }
    bool copy(ID3D11DeviceContext* context, ID3D11Texture2D* dest) {
        DXGI_OUTDUPL_FRAME_INFO info{};
        ComPtr<IDXGIResource> resource;
        auto hr = stream->AcquireNextFrame(0, &info, &resource);
        // No updates means the last complete image is still current. Never reuse it on access loss.
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) {
            if (!ready || !refresh) return false;
            refresh = false;
            return true;
        }
        HR(hr);
        struct Release { IDXGIOutputDuplication* p; ~Release() { p->ReleaseFrame(); } } guard{stream.Get()};
        ComPtr<ID3D11Texture2D> frame;
        HR(resource.As(&frame));
        D3D11_TEXTURE2D_DESC a{}, b{};
        frame->GetDesc(&a); dest->GetDesc(&b);
        if (a.Width != b.Width || a.Height != b.Height || a.Format != b.Format) HR(E_INVALIDARG);
        if (info.LastMouseUpdateTime.QuadPart) pointer = info.PointerPosition.Visible != FALSE;
        if (!ready || info.LastPresentTime.QuadPart) context->CopyResource(dest, frame.Get());
        ready = true;
        refresh = false;
        return true;
    }
};
