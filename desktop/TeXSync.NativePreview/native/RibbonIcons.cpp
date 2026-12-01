// SPDX-License-Identifier: Apache-2.0
#define NOMINMAX
#include "RibbonIcons.h"
#include "RibbonIcons.g.h"

#include <d3d11.h>
#include <shlwapi.h>
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <string>

using Microsoft::WRL::ComPtr;

namespace {
static_assert(std::ranges::is_sorted(ribbon::IconSources, {}, &ribbon::IconSource::id));

const ribbon::IconSource* Source(unsigned id) {
    const auto* end = std::end(ribbon::IconSources);
    const auto* icon = std::ranges::lower_bound(ribbon::IconSources, id, {}, &ribbon::IconSource::id);
    return icon != end && icon->id == id ? icon : nullptr;
}

void PaintToken(std::string& svg, std::string_view token, UINT32 rgb) {
    char hex[8]{};
    std::snprintf(hex, sizeof(hex), "#%06X", rgb & 0xFFFFFFu);
    for (std::size_t offset = 0; (offset = svg.find(token, offset)) != std::string::npos; offset += 7)
        svg.replace(offset, token.size(), hex);
}
}

RibbonIcons::~RibbonIcons() {
    Clear();
    if (memory) DeleteDC(memory);
}

bool RibbonIcons::Initialize() {
    ComPtr<ID3D11Device> adapter;
    if (FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                               nullptr, 0, D3D11_SDK_VERSION, &adapter, nullptr, nullptr))) return false;
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<ID2D1Device> device;
    ComPtr<ID2D1DeviceContext> base;
    if (FAILED(adapter.As(&dxgi)) || FAILED(D2D1CreateDevice(dxgi.Get(), nullptr, &device)) ||
        FAILED(device->CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS_NONE, &base)) ||
        FAILED(base.As(&context))) return false;
    context->SetDpi(96, 96);
    memory = CreateCompatibleDC(nullptr);
    return memory != nullptr;
}

bool RibbonIcons::Contains(unsigned id) { return Source(id) != nullptr; }

void RibbonIcons::Clear() {
    for (const auto& item : images) DeleteObject(item.image);
    images.clear();
}

HBITMAP RibbonIcons::Rasterize(unsigned id, int pixels, UINT32 base, UINT32 accent) {
    const auto* source = Source(id);
    if (!source) return nullptr;
    auto svg = std::string(source->svg);
    PaintToken(svg, "@base@", base);
    PaintToken(svg, "@accent@", accent);
    ComPtr<IStream> stream;
    stream.Attach(SHCreateMemStream(reinterpret_cast<const BYTE*>(svg.data()), static_cast<UINT>(svg.size())));
    ComPtr<ID2D1SvgDocument> document;
    if (!stream || FAILED(context->CreateSvgDocument(stream.Get(), D2D1::SizeF(16, 16), &document))) return nullptr;

    const auto extent = D2D1::SizeU(static_cast<UINT>(pixels), static_cast<UINT>(pixels));
    const auto format = D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_PREMULTIPLIED);
    ComPtr<ID2D1Bitmap1> target, readback;
    const auto renderProps = D2D1::BitmapProperties1(D2D1_BITMAP_OPTIONS_TARGET, format, 96, 96);
    const auto readProps = D2D1::BitmapProperties1(D2D1_BITMAP_OPTIONS_CPU_READ | D2D1_BITMAP_OPTIONS_CANNOT_DRAW,
                                                 format, 96, 96);
    if (FAILED(context->CreateBitmap(extent, nullptr, 0, &renderProps, &target)) ||
        FAILED(context->CreateBitmap(extent, nullptr, 0, &readProps, &readback))) return nullptr;

    context->SetTarget(target.Get());
    const auto scale = static_cast<float>(pixels) / 16;
    context->SetTransform(D2D1::Matrix3x2F::Scale(scale, scale));
    context->BeginDraw();
    context->Clear(D2D1::ColorF(0, 0.0f));
    context->DrawSvgDocument(document.Get());
    const auto rendered = context->EndDraw();
    context->SetTarget(nullptr);
    if (FAILED(rendered) || FAILED(readback->CopyFromBitmap(nullptr, target.Get(), nullptr))) return nullptr;

    D2D1_MAPPED_RECT mapped{};
    if (FAILED(readback->Map(D2D1_MAP_OPTIONS_READ, &mapped))) return nullptr;
    BITMAPINFO info{};
    info.bmiHeader = {sizeof(BITMAPINFOHEADER), pixels, -pixels, 1, 32, BI_RGB};
    void* raster = nullptr;
    auto bitmap = CreateDIBSection(memory, &info, DIB_RGB_COLORS, &raster, nullptr, 0);
    if (bitmap) {
        const auto rowBytes = static_cast<std::size_t>(pixels) * 4;
        for (int y = 0; y < pixels; ++y)
            std::memcpy(static_cast<BYTE*>(raster) + y * rowBytes, mapped.bits + y * mapped.pitch, rowBytes);
    }
    readback->Unmap();
    return bitmap;
}

void RibbonIcons::Draw(HDC destination, RECT bounds, unsigned id, int pixels, UINT32 base, UINT32 accent) {
    pixels = std::min({pixels, static_cast<int>(bounds.right - bounds.left), static_cast<int>(bounds.bottom - bounds.top)});
    if (pixels < 1 || !context || !Contains(id)) return;
    const auto found = std::ranges::find_if(images, [=](const Raster& item) {
        return item.id == id && item.pixels == pixels && item.base == base && item.accent == accent;
    });
    auto bitmap = found == images.end() ? nullptr : found->image;
    if (!bitmap) {
        bitmap = Rasterize(id, pixels, base, accent);
        if (!bitmap) return;
        if (images.size() >= 512) Clear();
        images.push_back({id, pixels, base, accent, bitmap});
    }
    const auto previous = SelectObject(memory, bitmap);
    AlphaBlend(destination, (bounds.left + bounds.right - pixels) / 2, (bounds.top + bounds.bottom - pixels) / 2,
               pixels, pixels, memory, 0, 0, pixels, pixels, BLENDFUNCTION{AC_SRC_OVER, 0, 255, AC_SRC_ALPHA});
    SelectObject(memory, previous);
}

bool RibbonIcons::Validate() {
    const auto hasPixels = [&](unsigned id, int pixels, UINT32 base, UINT32 accent) {
        const auto image = Rasterize(id, pixels, base, accent);
        if (!image) return false;
        DIBSECTION info{};
        const bool read = GetObjectW(image, sizeof(info), &info) == sizeof(info) && info.dsBm.bmBits;
        bool visible = false;
        if (read) {
            const auto* bgra = static_cast<const UINT32*>(info.dsBm.bmBits);
            visible = std::any_of(bgra, bgra + pixels * pixels, [](UINT32 pixel) { return pixel >> 24 != 0; });
        }
        DeleteObject(image);
        return visible;
    };
    for (const auto& source : ribbon::IconSources) {
        if (!hasPixels(source.id, 16, 0x18181B, 0x1E40AF)) {
            std::fprintf(stderr, "No se pudo renderizar el icono %u.\n", source.id);
            return false;
        }
    }
    return hasPixels(ribbon::Picture, 24, 0xF4F4F5, 0x93B5FF) &&
           hasPixels(ribbon::ExpandRibbon, 36, 0xFFFFFF, 0xFFFFFF);
}
