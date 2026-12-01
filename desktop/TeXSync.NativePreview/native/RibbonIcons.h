// SPDX-License-Identifier: Apache-2.0
#pragma once

#include <windows.h>
#include <d2d1_3.h>
#include <wrl/client.h>
#include <vector>

class RibbonIcons {
public:
    RibbonIcons() = default;
    RibbonIcons(const RibbonIcons&) = delete;
    RibbonIcons& operator=(const RibbonIcons&) = delete;
    ~RibbonIcons();

    bool Initialize();
    static bool Contains(unsigned id);
    bool Validate();
    void Clear();
    void Draw(HDC destination, RECT bounds, unsigned id, int pixels, UINT32 base, UINT32 accent);

private:
    struct Raster {
        unsigned id;
        int pixels;
        UINT32 base, accent;
        HBITMAP image;
    };

    HBITMAP Rasterize(unsigned id, int pixels, UINT32 base, UINT32 accent);
    Microsoft::WRL::ComPtr<ID2D1DeviceContext5> context;
    HDC memory{};
    std::vector<Raster> images;
};
