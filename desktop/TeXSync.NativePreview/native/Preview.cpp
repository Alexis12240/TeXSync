// SPDX-License-Identifier: Apache-2.0
#define NOMINMAX
#include <windows.h>
#include <windowsx.h>
#include <dwmapi.h>
#include <commdlg.h>
#include <commctrl.h>
#include <richedit.h>
#include <d2d1.h>
#include <dwrite.h>
#include <oleauto.h>
#include <oleacc.h>
#include <wrl/client.h>

#include "Ribbon.h"
#include "RibbonIcons.h"

#include <algorithm>
#include <array>
#include <cmath>
#include <deque>
#include <string>
#include <utility>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace {
struct PaperInfo { float width, height, fontSize; };

struct NativeApi {
    BSTR (__cdecl* readDocument)(PaperInfo* paper);
    int (__cdecl* applyText)(const wchar_t* text);
    int (__cdecl* exportPdf)(const wchar_t* path);
    int (__cdecl* saveProject)(const wchar_t* path, const wchar_t* title);
    int (__cdecl* configureTitleBar)(HWND hwnd, const RECT* regions, int count);
};

using namespace ribbon;

struct Palette {
    UINT32 workspace, tabBar, ribbon, border, ink, muted, accent, active, pressed, onAccent, hover, accentHover;
    std::array<UINT32, 5> iconAccents;
    bool highContrast = false;

    static Palette System() {
        HIGHCONTRASTW high{sizeof(HIGHCONTRASTW)};
        if (SystemParametersInfoW(SPI_GETHIGHCONTRAST, sizeof(high), &high, 0) &&
            (high.dwFlags & HCF_HIGHCONTRASTON)) {
            const auto window = SystemColor(COLOR_WINDOW);
            const auto text = SystemColor(COLOR_WINDOWTEXT);
            const auto highlight = SystemColor(COLOR_HIGHLIGHT);
            const auto button = SystemColor(COLOR_BTNFACE);
            return {window, button, button, text, text, SystemColor(COLOR_GRAYTEXT),
                    highlight, window, highlight, SystemColor(COLOR_HIGHLIGHTTEXT), button, highlight, {text, text, text, text, text}, true};
        }
        DWORD light = 1, size = sizeof(light);
        RegGetValueW(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
            L"AppsUseLightTheme", RRF_RT_REG_DWORD, nullptr, &light, &size);
        if (!light) return {0x211F1D, 0x292624, 0x302D2B, 0x49443F, 0xF6F2EF,
                           0xB8ADA4, 0x82BCFC, 0x3C4857, 0x4B5362, 0x171C24, 0x3F3C39, 0xA2CDFF, {0x93B5FF, 0x6EE7D8, 0xFCD38D, 0xC4B5FD, 0xF9A8C9}};
        return {0xE9EDF4, 0xF6F8FC, 0xFFFFFF, 0xD8E0EB, 0x1D2939,
                0x526176, 0x174EA6, 0xEAF2FD, 0xD9E9FE, 0xFFFFFF, 0xE5ECF7, 0x123F88, {0x1E40AF, 0x0F766E, 0x92400E, 0x6D28D9, 0xA61B50}};
    }

    static COLORREF Gdi(UINT32 rgb) { return RGB(rgb >> 16, rgb >> 8, rgb); }
    static UINT32 Rgb(COLORREF color) {
        return (static_cast<UINT32>(GetRValue(color)) << 16) |
               (static_cast<UINT32>(GetGValue(color)) << 8) | GetBValue(color);
    }

private:
    static UINT32 SystemColor(int index) {
        const auto color = GetSysColor(index);
        return static_cast<UINT32>(GetRValue(color)) << 16 |
               static_cast<UINT32>(GetGValue(color)) << 8 | GetBValue(color);
    }
};

class Preview {
public:
    explicit Preview(const NativeApi& callbacks) : api(callbacks) {}
    ~Preview() {
        if (window && IsWindow(window)) DestroyWindow(window);
        if (layoutDevice) DeleteDC(layoutDevice);
        if (richEdit) FreeLibrary(richEdit);
        if (brandIcon) DestroyIcon(brandIcon);
        if (smallIcon) DestroyIcon(smallIcon);
        if (titleFont) DeleteObject(titleFont);
        if (uiFont) DeleteObject(uiFont);
        if (groupLabelFont) DeleteObject(groupLabelFont);
        if (sampleFont) DeleteObject(sampleFont);
        if (headingFont) DeleteObject(headingFont);
        if (statusBrush) DeleteObject(statusBrush);
        if (cardBrush) DeleteObject(cardBrush);
    }

    int Run(bool smoke) {
        if (FAILED(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, factory.GetAddressOf())) ||
            FAILED(DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory),
                                      reinterpret_cast<IUnknown**>(textFactory.GetAddressOf()))) ||
            !(richEdit = LoadLibraryExW(L"Msftedit.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32))) return 2;


        const INITCOMMONCONTROLSEX common{sizeof(INITCOMMONCONTROLSEX), ICC_BAR_CLASSES};
        if (!InitCommonControlsEx(&common)) return 2;
        if (!icons.Initialize()) return 69;
        const HINSTANCE instance = GetModuleHandleW(nullptr);
        constexpr wchar_t className[] = L"TeXSync.NativePreview";
        WNDCLASSEXW registration{sizeof(WNDCLASSEXW)};
        registration.lpfnWndProc = WindowProc;
        registration.hInstance = instance;
        registration.hCursor = LoadCursorW(nullptr, IDC_ARROW);
        brandIcon = LoadBrandIcon(GetSystemMetrics(SM_CXICON));
        smallIcon = LoadBrandIcon(GetSystemMetrics(SM_CXSMICON));
        registration.hIconSm = smallIcon;
        registration.hIcon = brandIcon;
        registration.lpszClassName = className;
        if (!RegisterClassExW(&registration) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) return 3;

        RECT work{};
        SystemParametersInfoW(SPI_GETWORKAREA, 0, &work, 0);
        const auto width = std::min(1060L, work.right - work.left);
        const auto height = std::min(900L, work.bottom - work.top);
        const auto x = work.left + (work.right - work.left - width) / 2;
        const auto y = work.top + (work.bottom - work.top - height) / 2;
        window = CreateWindowExW(0, className, L"TeXSync",
            WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN, x, y, width, height,
            nullptr, nullptr, instance, this);
        if (!window) return 4;
        if (!api.configureTitleBar(window, nullptr, 0)) return 38;
        Layout();
        if (!captionInputReady) return 38;
        if (smoke) return icons.Validate() ? Smoke() : 70;
        ShowWindow(window, SW_SHOWNORMAL);
        UpdateWindow(window);

        MSG message{};
        BOOL result;
        while ((result = GetMessageW(&message, nullptr, 0, 0)) > 0) {
            if (message.message == WM_LBUTTONDOWN || message.message == WM_RBUTTONDOWN ||
                message.message == WM_MBUTTONDOWN || message.message == WM_NCLBUTTONDOWN) {
                SetKeyboardFocusCue(false);
                if (renameOpen && message.hwnd != titleButton && !IsRenameControl(message.hwnd))
                    CloseRename(false);
            }
            if (message.message == WM_KEYDOWN) {
                if (message.wParam == VK_TAB || message.wParam == VK_F6 || message.wParam == VK_SPACE ||
                    message.wParam == VK_RETURN ||
                    (message.wParam >= VK_PRIOR && message.wParam <= VK_DOWN))
                    SetKeyboardFocusCue(true);
                if (!(GetKeyState(VK_MENU) & 0x8000) &&
                    HandleKey(message.wParam, GetFocus(), (GetKeyState(VK_CONTROL) & 0x8000) != 0,
                              (GetKeyState(VK_SHIFT) & 0x8000) != 0)) continue;
            }
            if (GetFocus() != edit && (message.message == WM_KEYDOWN || message.message == WM_KEYUP) &&
                message.wParam == VK_TAB && IsDialogMessageW(window, &message)) continue;

            if (message.message == WM_MOUSEWHEEL && HandleWheel(message.wParam, message.lParam)) continue;
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        return result < 0 ? 5 : static_cast<int>(message.wParam);
    }

private:
    enum class PopupRowKind { Command, Title, Section };
    struct PopupRow {
        MSAAMENUINFO accessible{};
        std::wstring label;
        std::wstring detail;
        Id icon{};
        wchar_t symbol{};
        PopupRowKind kind{};

        PopupRow(const wchar_t* name, const wchar_t* description, Id artwork, wchar_t character, PopupRowKind rowKind)
            : label(name), detail(description ? description : L""), icon(artwork), symbol(character), kind(rowKind) {
            accessible = {MSAA_MENU_SIG, static_cast<DWORD>(label.size()), label.data()};
        }
    };
    using PopupRows = std::deque<PopupRow>;

    const NativeApi& api;
    HWND window{}, foldButton{}, overflowTabs{}, overflowGroups{}, statusBar{}, edit{}, searchBox{}, searchNext{}, searchClose{}, searchPrevious{}, searchPanel{}, searchCount{};
    std::array<HWND, std::size(Tabs)> tabs{};
    std::array<HWND, std::size(Actions)> buttons{};
    std::array<HWND, std::size(InsertGroups)> groupButtons{};
    enum class RibbonButton { Standard, Tile, CompactLabel, CompactIcon };
    struct GroupSlot { int x{}, width{}, menuWidth{}; size_t direct{}; bool stacked{}, labels = true; };
    std::array<GroupSlot, std::size(InsertGroups)> slots{};
    HWND brandLabel{}, brandImage{}, titleButton{}, autosaveButton{}, commentsButton{}, settingsButton{};
    HWND hoverButton{};
    HWND renamePanel{}, renameLabel{}, renameBox{}, renameApply{}, renameCancel{};
    bool renameOpen{}, keyboardFocusCue{};
    std::wstring documentTitle = L"Documento sin título";
    HWND singlePane{}, splitPane{}, finalView{};
    HWND zoomOut{}, zoomIn{}, zoomOptions{}, zoomSlider{}, verticalScroll{}, horizontalScroll{};
    RECT modeTrack{}, viewport{};
    int scrollX{}, scrollY{};
    int manualZoom{}, wheelZoomDelta{};
    static constexpr int MinimumZoom = 15;
    static constexpr int MaximumZoom = 500;
    static constexpr int ZoomStep = 10;
    HICON brandIcon{}, smallIcon{};
    bool autosave{}, projectDirty{};
    bool compactHeader{}, compactActions{};
    int captionHeight{}, captionInset{};
    bool captionInputReady{};
    std::wstring projectPath;
    static constexpr UINT_PTR SaveTimer = 1;
    enum class SaveMode { Manual, SaveAs, Autosave };
    static constexpr wchar_t EditorHint[] = L"Tab inserta una tabulaci\u00f3n \u00b7 F6 cambia de zona \u00b7 Ctrl+S guarda";
    size_t activeTab{}, shownTabs{}, shownGroups{};
    bool fitWidth{};
    HWND replaceBox{}, replaceCurrent{};
    bool searchOpen{}, replaceOpen{};
    std::vector<CHARRANGE> searchMatches;
    size_t selectedMatch{};
    std::array<bool, std::size(Actions)> featuredButtons{};
    std::array<RibbonButton, std::size(Actions)> ribbonButtons{};
    std::array<IconTone, std::size(Actions)> ribbonTones{};
    HMODULE richEdit{};
    HDC layoutDevice{};
    static constexpr float PaperMarginPoints = 48.0f;
    Palette theme{};
    mutable RibbonIcons icons;
    HFONT titleFont{}, uiFont{}, groupLabelFont{}, sampleFont{}, headingFont{};
    HBRUSH statusBrush{}, cardBrush{};
    ComPtr<ID2D1Factory> factory;
    ComPtr<IDWriteFactory> textFactory;
    ComPtr<IDWriteTextFormat> groupFormat;
    ComPtr<ID2D1HwndRenderTarget> target;
    mutable ComPtr<ID2D1DCRenderTarget> switchTarget;
    const D2D1_RENDER_TARGET_PROPERTIES switchTargetProperties = D2D1::RenderTargetProperties(
        D2D1_RENDER_TARGET_TYPE_DEFAULT, D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE), 96, 96);
    PaperInfo paper{};
    bool updatingEditor{};
    int editorZoom{};
    bool collapsed{}, temporary{};
    bool CommandsVisible() const { return !collapsed || temporary; }
    UINT dpi = 96;
    float pageX{}, pageY{}, scale = 1;
    bool documentPositioned{};

    static LRESULT CALLBACK WindowProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam) {
        if (message == WM_NCCREATE) {
            auto* self = static_cast<Preview*>(reinterpret_cast<CREATESTRUCTW*>(lParam)->lpCreateParams);
            self->window = hwnd;
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
        }
        auto* self = reinterpret_cast<Preview*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
        return self ? self->Handle(message, wParam, lParam) : DefWindowProcW(hwnd, message, wParam, lParam);
    }

    LRESULT Handle(UINT message, WPARAM wParam, LPARAM lParam) {
        switch (message) {
        case WM_CREATE:
            dpi = GetDpiForWindow(window);
            UpdateTheme();
            UpdateFonts();
            return CreateControls() ? 0 : -1;
        case WM_HSCROLL:
        case WM_VSCROLL:
            if (zoomSlider && reinterpret_cast<HWND>(lParam) == zoomSlider) {
                SetZoom(ZoomFromSlider(static_cast<int>(SendMessageW(zoomSlider, TBM_GETPOS, 0, 0))));
                return 0;
            }
            if (const auto source = reinterpret_cast<HWND>(lParam);
                source && (source == horizontalScroll || source == verticalScroll)) {
                ScrollPage(source, LOWORD(wParam));
                return 0;
            }
            break;
        case WM_TIMER:
            if (wParam == SaveTimer) {
                KillTimer(window, SaveTimer);
                if (autosave && !projectPath.empty()) PersistProject(SaveMode::Autosave);
                return 0;
            }
            break;
        case WM_SIZE:
            if (target) {
                if (FAILED(target->Resize(D2D1::SizeU(LOWORD(lParam), HIWORD(lParam))))) target.Reset();
            }
            Layout();
            return 0;
        case WM_DPICHANGED: {
            dpi = HIWORD(wParam);
            icons.Clear();
            UpdateFonts();
            const auto& bounds = *reinterpret_cast<RECT*>(lParam);
            SetWindowPos(window, nullptr, bounds.left, bounds.top, bounds.right - bounds.left,
                         bounds.bottom - bounds.top, SWP_NOZORDER | SWP_NOACTIVATE);
            Layout();
            return 0;
        }
        case WM_GETMINMAXINFO: {
            auto& info = *reinterpret_cast<MINMAXINFO*>(lParam);
            info.ptMinTrackSize = {Pixels(800), Pixels(450)};
            return 0;
        }
        case WM_COMMAND:
            if (LOWORD(wParam) == Body && HIWORD(wParam) == EN_CHANGE && !updatingEditor) {
                Publish();
                if (searchOpen) RefreshSearch(false);
                ScheduleAutosave();
            }
            if (LOWORD(wParam) == SearchInput && HIWORD(wParam) == EN_CHANGE && searchOpen)
                RefreshSearch();
            if (HIWORD(wParam) == EN_SETFOCUS || HIWORD(wParam) == EN_KILLFOCUS) {
                const auto source = reinterpret_cast<HWND>(lParam);
                if (source == searchBox || source == replaceBox) InvalidateRect(searchPanel, nullptr, FALSE);
                if (source == renameBox) InvalidateRect(renamePanel, nullptr, FALSE);
            }
            if (HIWORD(wParam) == BN_CLICKED) Invoke(LOWORD(wParam));
            return 0;

        case WM_ACTIVATE:
            if (LOWORD(wParam) == WA_INACTIVE && renameOpen) CloseRename(false);
            break;
        case WM_SETTINGCHANGE:
        case WM_SYSCOLORCHANGE:
        case WM_THEMECHANGED:
            UpdateTheme();
            return 0;
        case WM_MEASUREITEM: {
            auto& item = *reinterpret_cast<MEASUREITEMSTRUCT*>(lParam);
            if (item.CtlType == ODT_MENU && item.itemData) {
                MeasurePopupRow(item);
                return TRUE;
            }
            break;
        }
        case WM_MENUCHAR:
            return MatchPopupLetter(static_cast<wchar_t>(LOWORD(wParam)), reinterpret_cast<HMENU>(lParam));
        case WM_DRAWITEM: {
            const auto& item = *reinterpret_cast<DRAWITEMSTRUCT*>(lParam);
            if (item.CtlType == ODT_MENU && item.itemData) {
                DrawPopupRow(item);
                return TRUE;
            }
            if (item.hwndItem == brandImage) {
                FillRect(item.hDC, &item.rcItem, statusBrush);
                if (smallIcon) DrawIconEx(item.hDC, 0, 0, smallIcon, Pixels(17), Pixels(17), 0, nullptr, DI_NORMAL);
                return TRUE;
            }
            if (item.hwndItem == searchPanel || item.hwndItem == renamePanel) {
                DrawCard(item);
                return TRUE;
            }
            if (item.CtlType == ODT_BUTTON) {
                DrawButton(item);
                return TRUE;
            }
            break;
        }
        case WM_CTLCOLOREDIT:
            if ((reinterpret_cast<HWND>(lParam) == searchBox || reinterpret_cast<HWND>(lParam) == replaceBox ||
                 reinterpret_cast<HWND>(lParam) == renameBox) && statusBrush) {
                const auto dc = reinterpret_cast<HDC>(wParam);
                SetTextColor(dc, Palette::Gdi(theme.ink));
                SetBkColor(dc, Palette::Gdi(theme.tabBar));
                return reinterpret_cast<LRESULT>(statusBrush);
            }
            break;
        case WM_CTLCOLORSTATIC: {
            const auto source = reinterpret_cast<HWND>(lParam);
            if ((source == statusBar || source == searchCount || source == brandLabel || source == renameLabel) && statusBrush) {
                const bool inCard = source == searchCount || source == renameLabel;
                const auto dc = reinterpret_cast<HDC>(wParam);
                SetTextColor(dc, Palette::Gdi(source == brandLabel || source == renameLabel ? theme.ink : theme.muted));
                SetBkColor(dc, Palette::Gdi(inCard ? theme.ribbon : theme.tabBar));
                return reinterpret_cast<LRESULT>(inCard ? cardBrush : statusBrush);
            }
            break;
        }

        case WM_PAINT:
            Paint();
            return 0;
        case WM_ERASEBKGND:
            return 1;
        case WM_CLOSE:
            if (autosave && projectDirty && !projectPath.empty() && !PersistProject(SaveMode::Autosave) &&
                MessageBoxW(window, L"No se pudo autoguardar. ¿Cerrar sin guardar?", L"TeXSync",
                            MB_ICONWARNING | MB_YESNO | MB_DEFBUTTON2) != IDYES) return 0;
            DestroyWindow(window);
            return 0;
        case WM_DESTROY:
            KillTimer(window, SaveTimer);
            PostQuitMessage(0);
            return 0;
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    static HICON LoadBrandIcon(int size) {
        wchar_t module[MAX_PATH]{};
        const auto length = GetModuleFileNameW(nullptr, module, static_cast<DWORD>(std::size(module)));
        if (!length || length >= std::size(module)) return nullptr;
        auto path = std::wstring(module, length);
        const auto slash = path.find_last_of(L"\\/");
        if (slash == std::wstring::npos) return nullptr;
        path.replace(slash + 1, std::wstring::npos, L"TeXSync.ico");
        return static_cast<HICON>(LoadImageW(nullptr, path.c_str(), IMAGE_ICON, size, size, LR_LOADFROMFILE));
    }

    int Pixels(int dip) const { return MulDiv(dip, static_cast<int>(dpi), 96); }

    void SetHoverButton(HWND control) {
        if (control == hoverButton) return;
        const auto previous = hoverButton;
        hoverButton = control;
        if (previous) InvalidateRect(previous, nullptr, FALSE);
        if (control) InvalidateRect(control, nullptr, FALSE);
    }

    static LRESULT CALLBACK ButtonProc(HWND control, UINT message, WPARAM wParam, LPARAM lParam,
                                       UINT_PTR id, DWORD_PTR data) {
        auto& self = *reinterpret_cast<Preview*>(data);
        switch (message) {
        case WM_MOUSEMOVE:
            if (IsWindowEnabled(control) && self.hoverButton != control) {
                TRACKMOUSEEVENT event{sizeof(TRACKMOUSEEVENT), TME_LEAVE, control, 0};
                TrackMouseEvent(&event);
                self.SetHoverButton(control);
            }
            break;
        case WM_ENABLE:
        case WM_SHOWWINDOW:
            if (wParam) break;
            [[fallthrough]];
        case WM_MOUSELEAVE:
            if (self.hoverButton == control) self.SetHoverButton(nullptr);
            break;
        case WM_NCDESTROY:
            if (self.hoverButton == control) self.hoverButton = nullptr;
            RemoveWindowSubclass(control, ButtonProc, id);
            break;
        }
        return DefSubclassProc(control, message, wParam, lParam);
    }

    HWND Control(const wchar_t* type, const wchar_t* label, DWORD style, WORD id) {
        const auto control = CreateWindowExW(0, type, label, WS_CHILD | WS_CLIPSIBLINGS | style, 0, 0, 0, 0, window,
            reinterpret_cast<HMENU>(static_cast<UINT_PTR>(id)), GetModuleHandleW(nullptr), nullptr);
        if (control && lstrcmpW(type, L"BUTTON") == 0 &&
            !SetWindowSubclass(control, ButtonProc, 1, reinterpret_cast<DWORD_PTR>(this))) {
            DestroyWindow(control);
            return nullptr;
        }
        return control;
    }

    void AddCommandHints() const {
        const auto tooltip = CreateWindowExW(0, TOOLTIPS_CLASSW, nullptr, WS_POPUP | TTS_NOPREFIX | TTS_ALWAYSTIP,
            CW_USEDEFAULT, CW_USEDEFAULT, CW_USEDEFAULT, CW_USEDEFAULT, window, nullptr, GetModuleHandleW(nullptr), nullptr);
        if (!tooltip) return;
        const std::pair<HWND, const wchar_t*> hints[] = {
            {autosaveButton, L"Activar o desactivar el autoguardado"},
            {buttons[ActionIndex(Save)], L"Guardar proyecto (Ctrl+S)"},
            {buttons[ActionIndex(Undo)], L"Deshacer (Ctrl+Z)"},
            {buttons[ActionIndex(Redo)], L"Rehacer (Ctrl+Y)"},
            {titleButton, L"Cambiar el nombre del documento"},
        };
        const auto add = [&](HWND control, const wchar_t* label) {
            TTTOOLINFOW tool{sizeof(TTTOOLINFOW), TTF_IDISHWND | TTF_SUBCLASS, window,
                            reinterpret_cast<UINT_PTR>(control)};
            tool.lpszText = const_cast<wchar_t*>(label);
            SendMessageW(tooltip, TTM_ADDTOOLW, 0, reinterpret_cast<LPARAM>(&tool));
        };
        for (const auto& [control, label] : hints) add(control, label);
        for (size_t index = 0; index < buttons.size(); ++index) {
            const auto id = Actions[index].id;
            if (id != Save && id != Undo && id != Redo) add(buttons[index], Actions[index].label);
        }
    }

    bool CreateControls() {
        constexpr auto button = WS_TABSTOP | BS_OWNERDRAW;
        for (size_t index = 0; index < tabs.size(); ++index)
            tabs[index] = Control(L"BUTTON", Tabs[index].label, button, Tabs[index].id);
        for (size_t index = 0; index < buttons.size(); ++index)
            buttons[index] = Control(L"BUTTON", Actions[index].label, button, Actions[index].id);
        for (size_t index = 0; index < groupButtons.size(); ++index)
            groupButtons[index] = Control(L"BUTTON", L"", button, static_cast<WORD>(GroupButton + index));
        foldButton = Control(L"BUTTON", L"Contraer cinta", WS_VISIBLE | button, Fold);
        overflowTabs = Control(L"BUTTON", L"Más pestañas", button, MoreTabs);
        overflowGroups = Control(L"BUTTON", L"Más grupos", button, MoreGroups);
        brandImage = Control(L"STATIC", L"", WS_VISIBLE | SS_OWNERDRAW, 0);
        brandLabel = Control(L"STATIC", L"TeXSync", WS_VISIBLE | SS_CENTERIMAGE, 0);
        titleButton = Control(L"BUTTON", documentTitle.c_str(), WS_VISIBLE | button, RenameDocument);
        renamePanel = Control(L"STATIC", L"", SS_OWNERDRAW | SS_NOTIFY, 0);
        renameLabel = Control(L"STATIC", L"Nombre del documento", SS_CENTERIMAGE | SS_NOTIFY, 0);
        renameBox = Control(L"EDIT", L"", WS_TABSTOP | ES_AUTOHSCROLL, RenameInput);
        renameApply = Control(L"BUTTON", L"Aplicar", button, RenameApply);
        renameCancel = Control(L"BUTTON", L"Cancelar", button, RenameCancel);
        autosaveButton = Control(L"BUTTON", L"Autoguardado desactivado", WS_VISIBLE | button, Autosave);
        singlePane = Control(L"BUTTON", L"1 Panel", WS_VISIBLE | button, SinglePane);
        splitPane = Control(L"BUTTON", L"Dividida", WS_VISIBLE | button, SplitPane);
        finalView = Control(L"BUTTON", L"Vista final", WS_VISIBLE | button, FinalView);
        commentsButton = Control(L"BUTTON", L"Comentarios", WS_VISIBLE | button, Comments);
        settingsButton = Control(L"BUTTON", L"Configuraci\u00f3n", WS_VISIBLE | button, Settings);
        if (!brandImage || !brandLabel || !settingsButton || !titleButton || !autosaveButton || !singlePane || !splitPane || !finalView || !commentsButton) return false;
        if (!renamePanel || !renameLabel || !renameBox || !renameApply || !renameCancel) return false;
        SendMessageW(renameBox, WM_SETFONT, reinterpret_cast<WPARAM>(uiFont), FALSE);
        SendMessageW(renameLabel, WM_SETFONT, reinterpret_cast<WPARAM>(titleFont), FALSE);
        SendMessageW(renameBox, EM_SETLIMITTEXT, 120, 0);
        SendMessageW(brandLabel, WM_SETFONT, reinterpret_cast<WPARAM>(uiFont), FALSE);
        for (const auto child : {splitPane, finalView, commentsButton}) EnableWindow(child, FALSE);
        zoomOut = Control(L"BUTTON", L"Alejar", WS_VISIBLE | button, ZoomOut);
        zoomIn = Control(L"BUTTON", L"Acercar", WS_VISIBLE | button, ZoomIn);
        zoomOptions = Control(L"BUTTON", L"Opciones de zoom", WS_VISIBLE | button, ZoomOptions);
        zoomSlider = Control(TRACKBAR_CLASSW, L"Zoom de la hoja", WS_VISIBLE | WS_TABSTOP, 0);
        verticalScroll = Control(L"SCROLLBAR", L"Desplazamiento vertical de la hoja", SBS_VERT, 0);
        horizontalScroll = Control(L"SCROLLBAR", L"Desplazamiento horizontal de la hoja", SBS_HORZ, 0);
        if (!zoomOut || !zoomIn || !zoomSlider || !zoomOptions || !verticalScroll || !horizontalScroll) return false;
        SendMessageW(zoomSlider, TBM_SETRANGE, FALSE, MAKELPARAM(0, 200));
        SendMessageW(zoomSlider, TBM_SETTIC, 0, 100);
        SendMessageW(zoomSlider, TBM_SETPAGESIZE, 0, ZoomStep);
        statusBar = Control(L"STATIC", EditorHint, WS_VISIBLE | SS_LEFTNOWORDWRAP, 0);
        for (const auto& controls : {std::span{tabs}.subspan(0), std::span{buttons}.subspan(0),
                                    std::span{groupButtons}.subspan(0)}) {
            if (std::ranges::find(controls, nullptr) != controls.end()) return false;
        }
        searchPanel = Control(L"STATIC", L"", SS_OWNERDRAW | SS_NOTIFY, SearchPanel);
        searchCount = Control(L"STATIC", L"", SS_CENTER, SearchCount);
        searchPrevious = Control(L"BUTTON", L"Coincidencia anterior", button, SearchPrevious);
        searchBox = Control(L"EDIT", L"", WS_TABSTOP | ES_AUTOHSCROLL, SearchInput);
        searchNext = Control(L"BUTTON", L"Coincidencia siguiente", button, SearchNext);
        searchClose = Control(L"BUTTON", L"Cerrar búsqueda", button, SearchClose);
        replaceBox = Control(L"EDIT", L"", WS_TABSTOP | ES_AUTOHSCROLL, ReplaceInput);
        replaceCurrent = Control(L"BUTTON", L"Reemplazar actual", button, ReplaceCurrent);
        if (!foldButton || !overflowTabs || !overflowGroups || !statusBar ||
            !searchBox || !searchNext || !searchClose || !searchPanel || !searchCount || !searchPrevious || !replaceBox || !replaceCurrent) return false;
        SendMessageW(searchCount, WM_SETFONT, reinterpret_cast<WPARAM>(uiFont), FALSE);
        SendMessageW(searchBox, WM_SETFONT, reinterpret_cast<WPARAM>(uiFont), FALSE);
        SendMessageW(searchBox, EM_SETLIMITTEXT, 255, 0);
        SendMessageW(replaceBox, WM_SETFONT, reinterpret_cast<WPARAM>(uiFont), FALSE);
        SendMessageW(replaceBox, EM_SETLIMITTEXT, 255, 0);
        SendMessageW(replaceBox, EM_SETCUEBANNER, TRUE, reinterpret_cast<LPARAM>(L"Reemplazar por"));
        SendMessageW(searchBox, EM_SETCUEBANNER, TRUE, reinterpret_cast<LPARAM>(L"Buscar en el documento"));
        SendMessageW(statusBar, WM_SETFONT, reinterpret_cast<WPARAM>(uiFont), FALSE);
        edit = Control(MSFTEDIT_CLASS, L"", WS_VISIBLE | WS_TABSTOP | WS_VSCROLL |
            ES_MULTILINE | ES_AUTOVSCROLL | ES_WANTRETURN | ES_NOHIDESEL, Body);
        if (!edit || !LoadEditor()) return false;
        layoutDevice = CreateICW(L"DISPLAY", nullptr, nullptr, nullptr);
        const auto lineWidthTwips = std::lround((paper.width - 2 * PaperMarginPoints) * 20);
        if (!layoutDevice || !SendMessageW(edit, EM_SETTARGETDEVICE, reinterpret_cast<WPARAM>(layoutDevice), lineWidthTwips))
            return false;
        AddCommandHints();
        UpdateAvailability();
        Layout();
        return true;
    }

    size_t ActionIndex(WORD id) const {
        for (size_t index = 0; index < buttons.size(); ++index)
            if (Actions[index].id == id) return index;
        return buttons.size();
    }

    bool Enabled(const Action& action) const {
        if (!action.implemented || !edit) return false;
        if (action.id == Undo) return SendMessageW(edit, EM_CANUNDO, 0, 0) != 0;
        if (action.id == Redo) return SendMessageW(edit, EM_CANREDO, 0, 0) != 0;
        return true;
    }

    HWND ActiveTabButton() const {
        return activeTab < shownTabs ? tabs[activeTab] : overflowTabs;
    }

    void UpdateTheme() {
        theme = Palette::System();
        icons.Clear();
        const BOOL dark = theme.tabBar == 0x292624;
        DwmSetWindowAttribute(window, DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, sizeof(dark));
        if (statusBrush) DeleteObject(statusBrush);
        statusBrush = CreateSolidBrush(Palette::Gdi(theme.tabBar));
        if (cardBrush) DeleteObject(cardBrush);
        cardBrush = CreateSolidBrush(Palette::Gdi(theme.ribbon));
        RedrawWindow(window, nullptr, nullptr, RDW_INVALIDATE | RDW_ALLCHILDREN);
    }

    void UpdateFonts() {
        const auto oldTitle = titleFont;
        titleFont = CreateFontW(-Pixels(13), 0, 0, 0, FW_SEMIBOLD, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Segoe UI");
        if (renameLabel) SendMessageW(renameLabel, WM_SETFONT, reinterpret_cast<WPARAM>(titleFont), TRUE);
        if (oldTitle) DeleteObject(oldTitle);
        groupFormat.Reset();
        if (SUCCEEDED(textFactory->CreateTextFormat(L"Segoe UI", nullptr, DWRITE_FONT_WEIGHT_NORMAL,
            DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH_NORMAL, static_cast<float>(Pixels(11)), L"es-MX", &groupFormat))) {
            groupFormat->SetTextAlignment(DWRITE_TEXT_ALIGNMENT_CENTER);
        }
        const auto oldUi = uiFont;
        const auto oldGroupLabel = groupLabelFont;
        const auto oldSample = sampleFont;
        const auto oldHeading = headingFont;
        uiFont = CreateFontW(-Pixels(13), 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Segoe UI");
        groupLabelFont = CreateFontW(-Pixels(11), 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Segoe UI");
        sampleFont = CreateFontW(-Pixels(15), 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Georgia");
        headingFont = CreateFontW(-Pixels(16), 0, 0, 0, FW_BOLD, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Segoe UI");
        for (const auto child : {brandLabel, statusBar, searchBox, searchCount, replaceBox, renameBox})
            if (child) SendMessageW(child, WM_SETFONT, reinterpret_cast<WPARAM>(uiFont), TRUE);
        if (oldUi) DeleteObject(oldUi);
        if (oldGroupLabel) DeleteObject(oldGroupLabel);
        if (oldSample) DeleteObject(oldSample);
        if (oldHeading) DeleteObject(oldHeading);
    }

    Id ButtonArt(UINT id) const {
        if (id == Fold && !CommandsVisible()) return ExpandRibbon;
        if (id >= GroupButton && id < MoreGroups) {
            const auto index = id - GroupButton;
            const auto groups = Tabs[activeTab].groups;
            if (index < groups.size() && !slots[index].direct && groups[index].layout == GroupLayout::Tiles)
                return groups[index].commands.front();
            return GroupButton;
        }
        if ((id >= Home && id <= View) || (id >= SinglePane && id <= FinalView) ||
            id == RenameDocument || id == Font || id == FontSize || (id >= NormalStyle && id <= HeadingStyle) ||
            id == ZoomOptions || id == Autosave)
            return NoCommand;
        return static_cast<Id>(id);
    }

    void DrawArtwork(HDC dc, RECT bounds, Id id, int dip, IconTone tone, bool disabled,
                     bool monochrome = false) const {
        if (id == NoCommand) return;
        const auto base = disabled ? theme.muted : Palette::Rgb(GetTextColor(dc));
        auto accent = theme.iconAccents[static_cast<size_t>(tone)];
        if (theme.highContrast || monochrome) accent = base;
        else if (disabled) accent = ((accent & 0xFEFEFE) >> 1) + ((base & 0xFEFEFE) >> 1);
        icons.Draw(dc, bounds, id, Pixels(dip), base, accent);
    }

    void DrawDisclosure(HDC dc, RECT bounds, bool expanded, int dip, bool disabled) const {
        DrawArtwork(dc, bounds, expanded ? Fold : ExpandRibbon, dip, IconTone::Blue, disabled, true);
    }

    void DrawAutosaveSwitch(HDC dc, const RECT& bounds, UINT32 background) const {
        if (!switchTarget && FAILED(factory->CreateDCRenderTarget(
                &switchTargetProperties, &switchTarget))) return;
        if (FAILED(switchTarget->BindDC(dc, &bounds))) return;
        const float width = static_cast<float>(bounds.right - bounds.left);
        const float height = static_cast<float>(bounds.bottom - bounds.top);
        const float padding = static_cast<float>(Pixels(1));
        const float radius = (height - 2 * padding) / 2;
        const auto track = D2D1::RoundedRect(
            D2D1::RectF(padding, padding, width - padding, height - padding), radius, radius);
        const auto outline = theme.highContrast ? theme.ink : theme.muted;
        ComPtr<ID2D1SolidColorBrush> brush;
        if (FAILED(switchTarget->CreateSolidColorBrush(D2D1::ColorF(autosave ? theme.accent :
                theme.highContrast ? theme.tabBar : theme.border), &brush))) return;
        switchTarget->BeginDraw();
        switchTarget->Clear(D2D1::ColorF(background));
        switchTarget->FillRoundedRectangle(track, brush.Get());
        if (!autosave) {
            brush->SetColor(D2D1::ColorF(outline));
            switchTarget->DrawRoundedRectangle(track, brush.Get(), 2 * padding);
        }
        const float thumb = static_cast<float>(Pixels(autosave ? 9 : 6));
        const float inset = static_cast<float>(Pixels(13));
        brush->SetColor(D2D1::ColorF(autosave ? theme.onAccent : outline));
        switchTarget->FillEllipse(D2D1::Ellipse(D2D1::Point2F(autosave ? width - inset : inset, height / 2),
                                               thumb, thumb), brush.Get());
        if (FAILED(switchTarget->EndDraw())) {
            switchTarget.Reset();
            return;
        }
        if (autosave) {
            RECT mark = bounds;
            const auto center = bounds.right - Pixels(13);
            mark.left = center - Pixels(7);
            mark.right = center + Pixels(7);
            const auto oldColor = SetTextColor(dc, Palette::Gdi(theme.accent));
            DrawArtwork(dc, mark, RenameApply, 14, IconTone::Blue, false, true);
            SetTextColor(dc, oldColor);
        }
    }

    void DrawButton(const DRAWITEMSTRUCT& item) const {
        const bool disabled = (item.itemState & ODS_DISABLED) != 0;
        const bool pressed = !disabled && (item.itemState & ODS_SELECTED) != 0;
        const bool hover = !disabled && item.hwndItem == hoverButton;
        const bool focused = keyboardFocusCue && (item.itemState & ODS_FOCUS);
        const bool selected = item.CtlID == SinglePane || item.CtlID == Tabs[activeTab].id ||
                              (item.CtlID == MoreTabs && activeTab >= shownTabs) ||
                              ZoomChoiceSelected(item.CtlID);
        const bool tab = item.CtlID >= Home && item.CtlID <= MoreTabs;
        const bool primary = item.CtlID == Export || item.CtlID == RenameApply;
        const bool searchAction = item.CtlID == SearchPrevious || item.CtlID == SearchNext || item.CtlID == SearchClose;
        const bool styleSample = item.CtlID >= NormalStyle && item.CtlID <= HeadingStyle;
        const bool mode = item.CtlID >= SinglePane && item.CtlID <= FinalView;
        const bool zoomControl = item.CtlID >= ZoomOut && item.CtlID <= ZoomIn;
        const bool rename = item.CtlID == RenameDocument;
        const bool inCard = searchAction || item.CtlID == ReplaceCurrent || item.CtlID == RenameApply || item.CtlID == RenameCancel;
        const bool quickAction = item.CtlID == Save || item.CtlID == Undo || item.CtlID == Redo || item.CtlID == Autosave;

        const bool headerIcon = item.CtlID == Save || item.CtlID == Undo || item.CtlID == Redo ||
                                (compactHeader && item.CtlID == Comments) || (compactActions && item.CtlID == Export) || item.CtlID == Settings;
        const auto action = ActionIndex(static_cast<WORD>(item.CtlID));
        const auto groups = Tabs[activeTab].groups;
        const bool groupMenu = item.CtlID >= GroupButton && item.CtlID < GroupButton + groups.size();
        const auto groupIndex = groupMenu ? item.CtlID - GroupButton : 0;
        const bool tileMenu = groupMenu && groups[groupIndex].layout == GroupLayout::Tiles;
        const bool partialMenu = tileMenu && slots[groupIndex].direct != 0;
        const auto presentation = action < buttons.size() ? ribbonButtons[action] : RibbonButton::Standard;
        const bool tile = (tileMenu && !partialMenu) || presentation == RibbonButton::Tile;
        const bool row = presentation == RibbonButton::CompactLabel || presentation == RibbonButton::CompactIcon;
        const auto tone = tileMenu ? groups[groupIndex].tone : action < buttons.size() ? ribbonTones[action] : IconTone::Blue;
        const bool flat = zoomControl || item.CtlID == Fold || searchAction || rename || quickAction || tile || row || partialMenu;
        const bool iconOnly = (compactActions && item.CtlID == Autosave) || searchAction || headerIcon || partialMenu ||
                              item.CtlID == ZoomOut || item.CtlID == ZoomIn ||
                              (item.CtlID >= Bold && item.CtlID <= Spacing);
        const bool featured = action < buttons.size() && featuredButtons[action];
        const bool top = tab || item.CtlID == Fold || searchAction || item.CtlID == ReplaceCurrent ||
                         (item.CtlID >= Save && item.CtlID <= Comments) || zoomControl || item.CtlID == Settings || item.CtlID == Export || item.CtlID == Undo || item.CtlID == Redo || rename;
        auto area = item.rcItem;
        const auto dc = item.hDC;
        const auto saved = SaveDC(dc);
        SetDCBrushColor(dc, Palette::Gdi(mode ? theme.border : inCard ? theme.ribbon : top ? theme.tabBar : theme.ribbon));
        FillRect(dc, &area, reinterpret_cast<HBRUSH>(GetStockObject(DC_BRUSH)));

        const auto normal = inCard ? theme.ribbon : top || styleSample ? theme.tabBar : theme.ribbon;
        const auto background = pressed ? theme.pressed : primary ? (hover ? theme.accentHover : theme.accent) :
                                hover ? theme.hover : (selected || (rename && renameOpen)) ? theme.active : normal;
        const auto outline = primary && !pressed ? background : theme.border;
        if (mode && selected) {
            auto pill = area;
            const auto fill = pressed ? theme.pressed : hover ? theme.active : theme.ribbon;
            DrawRounded(dc, pill, Pixels(17), theme.accent, &fill);
        } else if (!mode && (!flat || pressed || hover || (rename && renameOpen))) {
            DrawRounded(dc, area, Pixels(9), flat ? background : outline, &background);
        }
        SelectObject(dc, GetStockObject(DC_BRUSH));
        SelectObject(dc, GetStockObject(DC_PEN));
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, Palette::Gdi(disabled ? theme.muted : primary && !pressed ? theme.onAccent :
                                     selected ? theme.accent : theme.ink));
        const auto artwork = ButtonArt(item.CtlID);
        const bool commandMenu = action < buttons.size() && !Actions[action].options.empty();
        const bool hasArtwork = RibbonIcons::Contains(artwork);
        if (tile) {
            DrawRibbonTile(item, artwork, tileMenu || commandMenu, tone, disabled);
        } else if (row) {
            DrawCompactRibbonCommand(item, artwork, commandMenu, presentation, tone, disabled);
        } else if (partialMenu) {
            DrawDisclosure(dc, area, false, 16, disabled);
        } else if (hasArtwork) {
            auto iconArea = area;
            if (featured) {
                iconArea.bottom = iconArea.top + Pixels(32);
                area.top = iconArea.bottom - Pixels(1);
            } else if (!iconOnly) {
                iconArea.left += Pixels(6);
                iconArea.right = iconArea.left + Pixels(17);
                area.left = iconArea.right + Pixels(2);
            }
            DrawArtwork(dc, iconArea, artwork, featured ? 24 : 16, tone, disabled, primary && !pressed);
        }
        if (item.CtlID == Autosave) {
            const int width = Pixels(44);
            const auto left = compactActions ? (area.left + area.right - width) / 2 : area.right - width - Pixels(6);
            const auto switchTop = (area.top + area.bottom - Pixels(26)) / 2;
            DrawAutosaveSwitch(dc, {left, switchTop, left + width, switchTop + Pixels(26)}, background);
            area.right = left - Pixels(6);
        }
        if (!tile && !row && rename) {
            auto arrow = area;
            arrow.right -= Pixels(4);
            arrow.left = arrow.right - Pixels(24);
            DrawDisclosure(dc, arrow, renameOpen, 24, disabled);
            area.left += Pixels(8);
            area.right = arrow.left - Pixels(2);
            SelectObject(dc, titleFont);
            DrawTextW(dc, documentTitle.c_str(), -1, &area,
                      DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS);
        } else if (!tile && !row && !iconOnly) {
            wchar_t label[40]{};
            if (item.CtlID == ZoomOptions)
                swprintf_s(label, L"%d %%", ZoomPercent());
            else if (item.CtlID == Autosave) wcscpy_s(label, L"Autoguardado");
            else GetWindowTextW(item.hwndItem, label, static_cast<int>(std::size(label)));
            SelectObject(dc, item.CtlID == HeadingStyle ? headingFont : styleSample ? sampleFont : uiFont);
            if (styleSample) {
                const wchar_t* sample = item.CtlID == HeadingStyle ? L"Título" : L"Aa";
                auto sampleArea = area;
                sampleArea.bottom = sampleArea.top + Pixels(32);
                DrawTextW(dc, sample, -1, &sampleArea, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
                area.top = sampleArea.bottom;
                SelectObject(dc, uiFont);
            }
            area.right -= Pixels(hasArtwork && !featured ? 5 : 0);
            DrawTextW(dc, label, -1, &area, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS);
        }
        if (focused) {
            auto focus = item.rcItem;
            InflateRect(&focus, -Pixels(2), -Pixels(2));
            DrawRounded(dc, focus, Pixels(7), theme.accent);
        }
        RestoreDC(dc, saved);
    }

    void DrawCompactRibbonCommand(const DRAWITEMSTRUCT& item, Id artwork, bool menu,
                                  RibbonButton presentation, IconTone tone, bool disabled) const {
        constexpr UINT flags = DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX;
        auto icon = item.rcItem;
        icon.left += Pixels(4);
        icon.right = icon.left + Pixels(16);
        DrawArtwork(item.hDC, icon, artwork, 16, tone, disabled);
        auto labelRect = item.rcItem;
        if (menu) {
            auto arrow = item.rcItem;
            arrow.left = arrow.right - Pixels(12);
            DrawDisclosure(item.hDC, arrow, false, 16, disabled);
            labelRect.right = arrow.left;
        }
        if (presentation != RibbonButton::CompactLabel) return;
        wchar_t label[64]{};
        GetWindowTextW(item.hwndItem, label, static_cast<int>(std::size(label)));
        labelRect.left = icon.right + Pixels(3);
        const wchar_t* caption = label;
        switch (item.CtlID) {
        case PaperSize: caption = L"Tama\u00f1o"; break;
        case Sources: caption = L"Fuentes"; break;
        case ShowMarkup: caption = L"Marcas"; break;
        case ReviewChanges: caption = L"Cambios"; break;
        }
        SelectObject(item.hDC, groupLabelFont);
        DrawTextW(item.hDC, caption, -1, &labelRect, flags | DT_END_ELLIPSIS);
    }

    void DrawRibbonTile(const DRAWITEMSTRUCT& item, Id artwork, bool menu, IconTone tone, bool disabled) const {
        auto icon = item.rcItem;
        icon.top += Pixels(3);
        icon.bottom = icon.top + Pixels(30);
        if (item.CtlID >= AcademicSample && item.CtlID <= ThesisSample)
            DrawThemeSample(item, icon);
        else
            DrawArtwork(item.hDC, icon, artwork, 24, tone, disabled);
        if (menu) {
            auto corner = icon;
            corner.left = corner.right - Pixels(15);
            corner.bottom = corner.top + Pixels(17);
            DrawDisclosure(item.hDC, corner, false, 16, disabled);
        }
        wchar_t label[64]{};
        GetWindowTextW(item.hwndItem, label, static_cast<int>(std::size(label)));
        const wchar_t* captionText = label;
        if (item.CtlID == BlankPage) captionText = L"En blanco";
        if (item.CtlID == CrossReference) captionText = L"Ref. cruzada";
        if (item.CtlID == FocusView) captionText = L"Enfoque";
        if (item.CtlID == PageMovement) captionText = L"Avance";
        if (item.CtlID == Navigation) captionText = L"Navegar";
        if (item.CtlID == TrackChanges) captionText = L"Seguir\ncambios";
        if (item.CtlID == Accessibility) captionText = L"Revisar\nacceso";
        if (item.CtlID == TableOfContents) captionText = L"Tabla de\ncontenido";
        if (item.CtlID == ReviewComments) captionText = L"Ver\ncomentarios";
        if (item.rcItem.right - item.rcItem.left < Pixels(65)) {
            if (item.CtlID == Header) captionText = L"Cabecera";
            if (item.CtlID == PageNumber) captionText = L"N\u00fam. de p\u00e1gina";
        }
        auto caption = item.rcItem;
        caption.left += Pixels(2);
        caption.right -= Pixels(2);
        caption.top = icon.bottom + Pixels(2);
        SelectObject(item.hDC, groupLabelFont);
        DrawTextW(item.hDC, captionText, -1, &caption, DT_CENTER | DT_WORDBREAK | DT_NOPREFIX | DT_END_ELLIPSIS);
    }

    void DrawThemeSample(const DRAWITEMSTRUCT& item, RECT sample) const {
        InflateRect(&sample, -Pixels(8), 0);
        DrawRounded(item.hDC, sample, Pixels(5), theme.border, &theme.tabBar);
        const auto saved = SaveDC(item.hDC);
        const auto color = item.CtlID == AcademicSample ? IconTone::Blue :
                           item.CtlID == ModernSample ? IconTone::Teal : IconTone::Violet;
        SetTextColor(item.hDC, Palette::Gdi(theme.iconAccents[static_cast<size_t>(color)]));
        SelectObject(item.hDC, item.CtlID == ModernSample ? headingFont : sampleFont);
        auto heading = sample;
        heading.left += Pixels(5);
        heading.bottom = heading.top + Pixels(19);
        DrawTextW(item.hDC, L"Aa", 2, &heading,
                  (item.CtlID == ThesisSample ? DT_CENTER : DT_LEFT) | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
        SelectObject(item.hDC, GetStockObject(DC_PEN));
        SetDCPenColor(item.hDC, Palette::Gdi(theme.muted));
        for (int line = 0; line < 2; ++line) {
            const int y = heading.bottom + Pixels(3 + line * 4);
            MoveToEx(item.hDC, sample.left + Pixels(5), y, nullptr);
            LineTo(item.hDC, sample.right - Pixels(5 + line * 7), y);
        }
        RestoreDC(item.hDC, saved);
    }

    void SetKeyboardFocusCue(bool enabled) {
        if (keyboardFocusCue == enabled) return;
        keyboardFocusCue = enabled;
        if (const auto focused = GetFocus()) InvalidateRect(focused, nullptr, FALSE);
    }

    static void DrawRounded(HDC dc, RECT bounds, int curves, UINT32 border, const UINT32* fill = nullptr) {
        const auto saved = SaveDC(dc);
        SelectObject(dc, GetStockObject(DC_PEN));
        SetDCPenColor(dc, Palette::Gdi(border));
        if (fill) {
            SelectObject(dc, GetStockObject(DC_BRUSH));
            SetDCBrushColor(dc, Palette::Gdi(*fill));
        } else {
            SelectObject(dc, GetStockObject(NULL_BRUSH));
        }
        RoundRect(dc, bounds.left, bounds.top, bounds.right, bounds.bottom, curves, curves);
        RestoreDC(dc, saved);
    }

    void DrawCard(const DRAWITEMSTRUCT& item) const {
        DrawRounded(item.hDC, item.rcItem, Pixels(16), theme.border, &theme.ribbon);
        const auto field = [&](HWND control) {
            RECT bounds{};
            GetWindowRect(control, &bounds);
            MapWindowPoints(HWND_DESKTOP, item.hwndItem, reinterpret_cast<POINT*>(&bounds), 2);
            InflateRect(&bounds, Pixels(8), Pixels(control == renameBox ? 7 : 5));
            const auto border = GetFocus() == control ? theme.accent : theme.border;
            DrawRounded(item.hDC, bounds, Pixels(8), border, &theme.tabBar);
        };
        if (item.hwndItem == renamePanel) {
            field(renameBox);
        } else {
            field(searchBox);
            if (replaceOpen) field(replaceBox);
        }
    }

    int Space() const { return Pixels(5); }
    int GroupSpace() const { return Pixels(11); }

    int ActionWidth(Id id) const { return Pixels(Actions[ActionIndex(id)].width); }

    int ColumnWidth(const Group& group, size_t index) const {
        const auto first = ActionWidth(group.commands[index]);
        return index + 1 == group.commands.size() ? first :
            std::max(first, ActionWidth(group.commands[index + 1]));
    }

    int FeaturedWidth(const Group& group) const {
        return std::max(Pixels(60), ActionWidth(group.commands.front()) - Pixels(20));
    }

    int FullWidth(const Group& group) const {
        switch (group.layout) {
        case GroupLayout::Font: return Pixels(151);
        case GroupLayout::Paragraph: return Pixels(145);
        case GroupLayout::Styles: return Pixels(199);
        case GroupLayout::Editing: return Pixels(124);
        default: break;
        }
        int width = group.layout == GroupLayout::Featured ? FeaturedWidth(group) + Space() : 0;
        for (size_t index = group.layout == GroupLayout::Featured ? 1 : 0; index < group.commands.size(); index += 2)
            width += ColumnWidth(group, index) + Space();
        return width - Space();
    }

    void LayoutGroup(const Group& group, int x, std::array<bool, std::size(Actions)>& visible) {
        const auto placeAction = [&](size_t index, int left, int top, int width, int height) {
            const auto action = ActionIndex(group.commands[index]);
            Place(buttons[action], x + Pixels(left), HeaderBottom() + Pixels(top), Pixels(width), Pixels(height));
            visible[action] = true;
        };
        if (group.layout == GroupLayout::Font) {
            placeAction(0, 0, 50, 101, 25);
            placeAction(1, 106, 50, 45, 25);
            for (int index = 0; index < 4; ++index)
                placeAction(static_cast<size_t>(index + 2), index * 37, 77, 32, 25);
            return;
        }
        if (group.layout == GroupLayout::Paragraph) {
            for (int index = 0; index < 10; ++index)
                placeAction(static_cast<size_t>(index), index % 5 * 30, 50 + index / 5 * 27, 25, 25);
            return;
        }
        if (group.layout == GroupLayout::Editing) {
            for (int index = 0; index < 3; ++index)
                placeAction(static_cast<size_t>(index), 0, 47 + index * 19, 124, 18);
            return;
        }
        if (group.layout == GroupLayout::Styles) {
            for (int index = 0; index < 3; ++index)
                placeAction(static_cast<size_t>(index), index * 68, 50, 63, 53);
            return;
        }
        size_t index = 0;
        if (group.layout == GroupLayout::Featured) {
            const auto action = ActionIndex(group.commands.front());
            const auto width = FeaturedWidth(group);
            featuredButtons[action] = true;
            visible[action] = true;
            Place(buttons[action], x, HeaderBottom() + Pixels(50), width, Pixels(53));
            x += width + Space();
            ++index;
        }
        while (index < group.commands.size()) {
            const auto width = ColumnWidth(group, index);
            for (int row = 0; row < 2 && index < group.commands.size(); ++row, ++index) {
                const auto action = ActionIndex(group.commands[index]);
                Place(buttons[action], x, HeaderBottom() + Pixels(50 + row * 27), width, Pixels(25));
                visible[action] = true;
            }
            x += width + Space();
        }
    }

    int PopupWidth(const Group& group) const {
        SIZE size{};
        const auto dc = GetDC(window);
        if (!dc) return Pixels(128);
        const auto old = SelectObject(dc, uiFont);
        GetTextExtentPoint32W(dc, group.label, lstrlenW(group.label), &size);
        SelectObject(dc, old);
        ReleaseDC(window, dc);
        return std::max(Pixels(80), static_cast<int>(size.cx) + Pixels(36));
    }

    static constexpr size_t CompactRows = 3;

    int CompactColumnWidth(std::span<const Id> commands, bool labels) const {
        int width = Pixels(29);
        for (const auto id : commands) {
            const auto& action = Actions[ActionIndex(id)];
            if (labels) width = std::max(width, Pixels(std::clamp(action.width - 8, 67, 132)));
            else if (!action.options.empty()) width = std::max(width, Pixels(34));
        }
        return width;
    }

    int SlotWidth(const Group& group, const GroupSlot& slot, size_t direct, int tileWidth) const {
        if (!direct) return slot.menuWidth;
        if (group.layout != GroupLayout::Tiles) return FullWidth(group);
        const int menu = direct < group.commands.size() ? Pixels(27) : 0;
        if (group.compact == CompactGroup::TilesOnly) tileWidth = std::max(tileWidth, Pixels(67));
        int width = static_cast<int>(direct) * tileWidth;
        if (slot.stacked) {
            width = tileWidth;
            for (size_t i = 1; i < direct; i += CompactRows)
                width += CompactColumnWidth(group.commands.subspan(i, std::min(CompactRows, direct - i)), slot.labels && i == 1);
        }
        return std::max(slot.menuWidth, width + menu);
    }

    void LayoutTiles(const Group& group, const GroupSlot& slot, int tileWidth,
                     std::array<bool, std::size(Actions)>& visible) {
        const auto place = [&](size_t index, RibbonButton presentation, int x, int y, int width, int height) {
            const auto action = ActionIndex(group.commands[index]);
            visible[action] = true;
            ribbonButtons[action] = presentation;
            ribbonTones[action] = group.tone;
            Place(buttons[action], slot.x + x, HeaderBottom() + Pixels(y), width, Pixels(height));
        };
        if (slot.stacked && slot.direct > 1) {
            place(0, RibbonButton::Tile, 0, 47, tileWidth, 65);
            int left = tileWidth;
            for (size_t i = 1; i < slot.direct; i += CompactRows) {
                const auto rows = std::min(CompactRows, slot.direct - i);
                const bool labels = slot.labels && i == 1;
                const auto width = CompactColumnWidth(group.commands.subspan(i, rows), labels);
                const auto presentation = labels ? RibbonButton::CompactLabel : RibbonButton::CompactIcon;
                for (size_t row = 0; row < rows; ++row)
                    place(i + row, presentation, left, 48 + static_cast<int>(row) * 21, width, 20);
                left += width;
            }
            return;
        }
        const int menu = slot.direct < group.commands.size() ? Pixels(27) : 0;
        const int available = slot.width - menu;
        for (size_t i = 0; i < slot.direct; ++i) {
            const auto left = MulDiv(available, static_cast<int>(i), static_cast<int>(slot.direct));
            const auto right = MulDiv(available, static_cast<int>(i + 1), static_cast<int>(slot.direct));
            place(i, RibbonButton::Tile, left, 47, right - left, 65);
        }
    }

    void Place(HWND control, int x, int y, int width, int height) const {
        MoveWindow(control, x, y, width, height, TRUE);
        ShowWindow(control, SW_SHOWNA);
    }

    int HeaderBottom() const { return captionHeight ? captionHeight : Pixels(48); }

    void LayoutHeader(int width) {
        const int metrics = api.configureTitleBar(window, nullptr, 0);
        captionHeight = HIWORD(metrics);
        captionInset = LOWORD(metrics);
        compactHeader = width < Pixels(1190);
        compactActions = width < Pixels(1100);
        const int height = Pixels(30);
        const int row = (HeaderBottom() - height) / 2;
        const int center = row + height / 2;
        Place(brandImage, Pixels(11), center - Pixels(17) / 2, Pixels(17), Pixels(17));
        Place(brandLabel, Pixels(34), row, Pixels(51), height);
        const int autosaveWidth = Pixels(compactActions ? 50 : 142);
        Place(autosaveButton, Pixels(89), row, autosaveWidth, height);
        int x = Pixels(94) + autosaveWidth;
        for (const auto id : {Save, Undo, Redo}) {
            Place(buttons[ActionIndex(id)], x, row, Pixels(30), height);
            x += Pixels(33);
        }
        const auto titleLeft = x + Pixels(2);

        const auto edge = width - (captionInset ? captionInset : Pixels(140)) - Pixels(7);
        const int exportWidth = Pixels(compactActions ? 34 : 114);
        const int commentsWidth = Pixels(compactHeader ? 28 : 105);
        const auto exportLeft = edge - exportWidth;
        const auto commentsLeft = exportLeft - Pixels(4) - commentsWidth;
        const auto settingsLeft = commentsLeft - Pixels(32);
        Place(settingsButton, settingsLeft, row, Pixels(30), height);
        Place(commentsButton, commentsLeft, row, commentsWidth, height);
        Place(buttons[ActionIndex(Export)], exportLeft, row, exportWidth, height);

        const int trackWidth = Pixels(204);
        const auto latestTrack = settingsLeft - trackWidth - Pixels(7);
        const auto earliestTrack = std::min(latestTrack, titleLeft + Pixels(187));
        const auto middle = std::clamp((width - trackWidth) / 2, earliestTrack, latestTrack);
        SIZE titleExtent{};
        if (const auto dc = GetDC(titleButton)) {
            const auto previous = SelectObject(dc, titleFont);
            GetTextExtentPoint32W(dc, documentTitle.data(), static_cast<int>(documentTitle.size()), &titleExtent);
            SelectObject(dc, previous);
            ReleaseDC(titleButton, dc);
        }
        const int availableTitleWidth = std::clamp(middle - titleLeft - Pixels(8), 1, Pixels(300));
        const int titleWidth = std::min<int>(availableTitleWidth, titleExtent.cx + Pixels(38));
        Place(titleButton, titleLeft, row, titleWidth, height);
        const int trackHeight = Pixels(26);
        const int trackTop = center - trackHeight / 2;
        modeTrack = {middle, trackTop, middle + trackWidth, trackTop + trackHeight};
        const int inset = Pixels(3);
        const int content = trackWidth - 2 * inset;
        const std::array modes{singlePane, splitPane, finalView};
        for (int i = 0; i < static_cast<int>(modes.size()); ++i) {
            const int left = MulDiv(content, i, static_cast<int>(modes.size()));
            const int right = MulDiv(content, i + 1, static_cast<int>(modes.size()));
            Place(modes[i], middle + inset + left, trackTop + inset, right - left, trackHeight - 2 * inset);
        }

        const RECT interactive[] = {
            {Pixels(89), row, titleLeft + titleWidth, row + height},
            modeTrack,
            {settingsLeft, row, edge, row + height}
        };
        captionInputReady = api.configureTitleBar(window, interactive, static_cast<int>(std::size(interactive))) != 0;
    }

    void LayoutRibbon(int width) {
        const auto left = Pixels(18);
        const auto right = width - Pixels(18);
        const auto rightTabs = right - Pixels(147) - Pixels(10);
        const auto top = HeaderBottom();
        MoveWindow(foldButton, right - Pixels(147), top + Pixels(8), Pixels(147), Pixels(28), TRUE);

        int total = left;
        for (const auto& tab : Tabs) total += Pixels(tab.width) + Space();
        const bool tabsOverflow = total - Space() > rightTabs;
        const auto tabLimit = rightTabs - (tabsOverflow ? Pixels(142) + Space() : 0);
        int x = left;
        shownTabs = 0;
        for (size_t index = 0; index < tabs.size(); ++index) {
            const int tabWidth = Pixels(Tabs[index].width);
            if (shownTabs == index && x + tabWidth <= tabLimit) {
                Place(tabs[index], x, top + Pixels(8), tabWidth, Pixels(28));
                x += tabWidth + Space();
                ++shownTabs;
            } else ShowWindow(tabs[index], SW_HIDE);
        }
        if (shownTabs < tabs.size()) {
            SetWindowTextW(overflowTabs, activeTab < shownTabs ? L"Más pestañas" : Tabs[activeTab].label);
            Place(overflowTabs, x, top + Pixels(8), Pixels(142), Pixels(28));
        } else ShowWindow(overflowTabs, SW_HIDE);

        const auto groups = Tabs[activeTab].groups;
        shownGroups = 0;
        const int room = right - left;
        const auto measure = [&](int tileWidth) {
            int used = 0;
            for (size_t index = 0; index < groups.size(); ++index) {
                auto& slot = slots[index];
                slot.width = SlotWidth(groups[index], slot, slot.direct, tileWidth);
                used += slot.width + GroupSpace();
            }
            return used;
        };
        for (size_t index = 0; index < groups.size(); ++index) {
            const auto& group = groups[index];
            const int popup = PopupWidth(group);
            const int minimum = group.layout == GroupLayout::Tiles ?
                std::clamp(popup - Pixels(30), Pixels(62), Pixels(110)) : popup;
            slots[index] = {0, 0, minimum, group.commands.size()};
        }
        int tileWidth = Pixels(65);
        total = measure(tileWidth);
        if (total - GroupSpace() > room || width < Pixels(1150)) {
            tileWidth = Pixels(58);
            for (size_t index = 0; index < groups.size(); ++index) {
                auto& slot = slots[index];
                if (groups[index].layout != GroupLayout::Tiles || slot.direct < 2 || groups[index].compact == CompactGroup::TilesOnly) continue;
                auto stacked = slot;
                stacked.stacked = true;
                const auto tolerance = groups[index].compact == CompactGroup::KeepLabels ? Pixels(18) : 0;
                if (SlotWidth(groups[index], stacked, slot.direct, tileWidth) <=
                    SlotWidth(groups[index], slot, slot.direct, tileWidth) + tolerance)
                    slot.stacked = true;
            }
            total = measure(tileWidth);
        }
        while (total - GroupSpace() > room) {
            // Prefer shrinking the command presentation before moving commands into menus.
            size_t best = groups.size();
            int saving = 0;
            for (size_t index = 0; index < groups.size(); ++index) {
                const auto& slot = slots[index];
                if (groups[index].layout != GroupLayout::Tiles || slot.direct < 2 || (slot.stacked && !slot.labels) ||
                    groups[index].compact == CompactGroup::TilesOnly ||
                    (groups[index].compact == CompactGroup::KeepLabels && width >= Pixels(900)))
                    continue;
                auto compact = slot;
                compact.stacked = true;
                compact.labels = false;
                const auto reduction = slot.width - SlotWidth(groups[index], compact, slot.direct, tileWidth);
                if (reduction > saving) {
                    saving = reduction;
                    best = index;
                }
            }
            if (!saving) break;
            slots[best].stacked = true;
            slots[best].labels = false;
            slots[best].width -= saving;
            total -= saving;
        }
        while (total - GroupSpace() > room) {
            size_t best = groups.size(), nextDirect = 0;
            int saving = 0, bestPriority = -1;
            for (size_t index = groups.size(); index-- > 0;) {
                const auto& slot = slots[index];
                if (!slot.direct) continue;
                const auto& group = groups[index];
                auto next = group.layout == GroupLayout::Tiles ? slot.direct - 1 : 0;
                auto nextWidth = SlotWidth(group, slot, next, tileWidth);
                while (next && nextWidth >= slot.width)
                    nextWidth = SlotWidth(group, slot, --next, tileWidth);
                const int reduction = slot.width - nextWidth;
                const bool keepLabels = group.compact == CompactGroup::KeepLabels && width >= Pixels(900);
                const int priority = keepLabels ? static_cast<int>(slot.direct) : 100 + static_cast<int>(slot.direct);
                if (reduction <= 0 || priority < bestPriority ||
                    (priority == bestPriority && reduction <= saving)) continue;
                best = index;
                nextDirect = next;
                saving = reduction;
                bestPriority = priority;
            }
            if (!saving) break;
            slots[best].direct = nextDirect;
            slots[best].width -= saving;
            total -= saving;
        }

        const int readableTileWidth = Pixels(66);
        if (tileWidth < readableTileWidth && total - GroupSpace() < room) {
            int expanded = 0;
            for (size_t index = 0; index < groups.size(); ++index)
                expanded += SlotWidth(groups[index], slots[index], slots[index].direct, readableTileWidth) + GroupSpace();
            if (expanded - GroupSpace() <= room) {
                tileWidth = readableTileWidth;
                total = measure(tileWidth);
            }
        }

        size_t limit = groups.size();
        if (total - GroupSpace() > room) {
            while (limit > 0 && total + Pixels(118) > room) {
                --limit;
                total -= slots[limit].width + GroupSpace();
            }
        }

        featuredButtons.fill(false);
        ribbonButtons.fill(RibbonButton::Standard);
        std::array<bool, std::size(Actions)> visible{};
        for (const auto id : {Save, Undo, Redo, Export}) visible[ActionIndex(id)] = true;
        x = left;
        if (CommandsVisible()) {
            for (size_t index = 0; index < limit; ++index) {
                auto& slot = slots[index];
                slot.x = x;
                const auto& group = groups[index];
                if (slot.direct) {
                    if (group.layout == GroupLayout::Tiles) LayoutTiles(group, slot, tileWidth, visible);
                    else LayoutGroup(group, x, visible);
                }
                if (slot.direct < group.commands.size()) {
                    if (!slot.direct) {
                        SetWindowTextW(groupButtons[index], group.label);
                        const bool tile = group.layout == GroupLayout::Tiles;
                        Place(groupButtons[index], x, top + Pixels(tile ? 47 : 52), slot.width, Pixels(tile ? 65 : 34));
                    } else {
                        const auto label = std::wstring(L"M\u00e1s de ") + group.label;
                        SetWindowTextW(groupButtons[index], label.c_str());
                        Place(groupButtons[index], x + slot.width - Pixels(27), top + Pixels(48), Pixels(27), Pixels(62));
                    }
                }
                x += slot.width + GroupSpace();
                ++shownGroups;
            }
        }
        for (size_t index = 0; index < buttons.size(); ++index)
            if (!visible[index]) ShowWindow(buttons[index], SW_HIDE);
        for (size_t index = 0; index < groupButtons.size(); ++index)
            if (index >= shownGroups || slots[index].direct == groups[index].commands.size()) ShowWindow(groupButtons[index], SW_HIDE);
        if (CommandsVisible() && limit < groups.size())
            Place(overflowGroups, x, top + Pixels(52), Pixels(118), Pixels(34));
        else ShowWindow(overflowGroups, SW_HIDE);
        RedrawWindow(window, nullptr, nullptr, RDW_INVALIDATE | RDW_ALLCHILDREN);
    }

    bool LoadEditor() {
        BSTR original = api.readDocument(&paper);
        if (!original || paper.width <= 0 || paper.height <= 0 || paper.fontSize <= 0) {
            SysFreeString(original);
            return false;
        }
        updatingEditor = true;
        SendMessageW(edit, EM_SETTEXTMODE, TM_PLAINTEXT | TM_MULTILEVELUNDO, 0);
        SendMessageW(edit, EM_SETBKGNDCOLOR, 0, RGB(255, 255, 255));
        CHARFORMATW format{};
        format.cbSize = sizeof(format);
        format.dwMask = CFM_FACE | CFM_SIZE | CFM_COLOR;
        format.yHeight = static_cast<LONG>(std::lround(paper.fontSize * 20));
        format.crTextColor = RGB(39, 42, 41);
        wcscpy_s(format.szFaceName, L"Georgia");
        SendMessageW(edit, EM_SETCHARFORMAT, SCF_DEFAULT, reinterpret_cast<LPARAM>(&format));
        SetWindowTextW(edit, original);
        SysFreeString(original);
        SendMessageW(edit, EM_EMPTYUNDOBUFFER, 0, 0);
        SendMessageW(edit, EM_SETEVENTMASK, 0, ENM_CHANGE);
        updatingEditor = false;
        return true;
    }

    std::wstring EditorText() const {
        GETTEXTLENGTHEX lengthOptions{GTL_PRECISE | GTL_NUMCHARS | GTL_USECRLF, 1200};
        const auto length = SendMessageW(edit, EM_GETTEXTLENGTHEX, reinterpret_cast<WPARAM>(&lengthOptions), 0);
        std::wstring value(static_cast<size_t>(std::max<LRESULT>(0, length)) + 1, L'\0');
        GETTEXTEX options{static_cast<DWORD>(value.size() * sizeof(wchar_t)), GT_USECRLF, 1200, nullptr, nullptr};
        const auto copied = SendMessageW(edit, EM_GETTEXTEX,
            reinterpret_cast<WPARAM>(&options), reinterpret_cast<LPARAM>(value.data()));
        value.resize(static_cast<size_t>(std::max<LRESULT>(0, copied)));
        return value;
    }

    bool Publish() {
        const auto text = EditorText();
        const bool saved = api.applyText(text.c_str()) != 0;
        SetStatus(saved ? EditorHint :
                         L"El núcleo no aplicó la edición. El texto sigue en el editor.");
        UpdateAvailability();
        return saved;
    }

    void UpdateAvailability() const {
        for (size_t index = 0; index < buttons.size(); ++index)
            EnableWindow(buttons[index], Enabled(Actions[index]) || !Actions[index].options.empty());
    }

    int RibbonBottom() const { return HeaderBottom() + Pixels(CommandsVisible() ? 128 : 43); }

    void Layout() {
        RECT client{};
        if (paper.width <= 0 || paper.height <= 0 || !GetClientRect(window, &client)) return;
        const auto xRight = static_cast<int>(client.right);
        const auto bottom = static_cast<int>(client.bottom);
        LayoutHeader(xRight);
        LayoutRibbon(xRight);
        const auto statusTop = bottom - Pixels(33);
        const auto zoomLeft = xRight - Pixels(246);
        MoveWindow(statusBar, Pixels(15), statusTop + Pixels(8), std::max(1, zoomLeft - Pixels(24)), Pixels(19), TRUE);
        Place(zoomOut, zoomLeft, statusTop + Pixels(3), Pixels(26), Pixels(26));
        Place(zoomSlider, zoomLeft + Pixels(26), statusTop + Pixels(4), Pixels(126), Pixels(26));
        Place(zoomIn, zoomLeft + Pixels(152), statusTop + Pixels(3), Pixels(26), Pixels(26));
        Place(zoomOptions, zoomLeft + Pixels(178), statusTop + Pixels(3), Pixels(53), Pixels(26));
        LayoutPage();
        LayoutSearch(xRight);
        LayoutRename(xRight);
    }

    void LayoutPage() {
        RECT client{};
        GetClientRect(window, &client);
        const int statusTop = client.bottom - Pixels(33);
        const int xRight = client.right;
        const int top = RibbonBottom();
        const int padding = Pixels(18);
        const auto bar = GetSystemMetricsForDpi(SM_CXVSCROLL, dpi);
        const auto widthForFit = std::max(1, xRight - 2 * padding - (fitWidth && !manualZoom ? bar : 0));
        const auto heightForFit = std::max(1, statusTop - top - 2 * padding);
        const auto widthFit = static_cast<float>(widthForFit) / paper.width;
        scale = manualZoom > 0 ? static_cast<float>(manualZoom) * dpi / 7200.0f : fitWidth ? widthFit :
            std::min(widthFit, static_cast<float>(heightForFit) / paper.height);

        const int sheetWidth = static_cast<int>(std::ceil(paper.width * scale)) + 2 * padding;
        const int sheetHeight = static_cast<int>(std::ceil(paper.height * scale)) + 2 * padding;
        const int height = std::max(1, statusTop - top);
        const bool vertical = sheetHeight > height || (sheetWidth > xRight && sheetHeight > height - bar);
        const bool horizontal = sheetWidth > xRight - (vertical ? bar : 0);
        const int viewportWidth = std::max(1, xRight - (vertical ? bar : 0));
        const int viewportHeight = std::max(1, height - (horizontal ? bar : 0));
        viewport = {0, top, viewportWidth, top + viewportHeight};
        SetPageScroll(verticalScroll, scrollY, sheetHeight, viewportHeight, vertical,
                      viewportWidth, top, bar, viewportHeight);
        SetPageScroll(horizontalScroll, scrollX, sheetWidth, viewportWidth, horizontal,
                      0, top + viewportHeight, viewportWidth, bar);
        pageX = std::max(static_cast<float>(padding), (viewportWidth - paper.width * scale) / 2) - scrollX;
        pageY = static_cast<float>(top + padding - scrollY);
        documentPositioned = viewportHeight > 1 && viewportWidth > 1;
        if (documentPositioned) PlaceEditor();
        SendMessageW(zoomSlider, TBM_SETPOS, TRUE, SliderFromZoom(ZoomPercent()));
        InvalidateRect(zoomOptions, nullptr, FALSE);
        for (const auto id : {FitPage, FitWidth, ZoomActual})
            InvalidateRect(buttons[ActionIndex(id)], nullptr, FALSE);
        InvalidateRect(window, nullptr, FALSE);
    }

    int ZoomPercent() const {
        return static_cast<int>(std::lround(scale * 7200 / dpi));
    }

    static int ZoomFromSlider(int position) {
        return position <= 100 ? MinimumZoom + MulDiv(position, 100 - MinimumZoom, 100) :
            100 + MulDiv(position - 100, MaximumZoom - 100, 100);
    }

    static int SliderFromZoom(int percent) {
        percent = std::clamp(percent, MinimumZoom, MaximumZoom);
        return percent <= 100 ? MulDiv(percent - MinimumZoom, 100, 100 - MinimumZoom) :
            100 + MulDiv(percent - 100, 100, MaximumZoom - 100);
    }

    void SetZoom(int percent, const POINT* anchor = nullptr) {
        manualZoom = std::clamp(percent, MinimumZoom, MaximumZoom);
        const auto newScale = static_cast<float>(manualZoom) * dpi / 7200.0f;
        const auto ratio = newScale / scale;
        if (anchor) {
            const auto unscrolledX = std::max(static_cast<float>(Pixels(18)),
                (viewport.right - paper.width * newScale) / 2);
            scrollX = static_cast<int>(std::lround(unscrolledX - anchor->x + (anchor->x - pageX) * ratio));
            scrollY = static_cast<int>(std::lround(viewport.top + Pixels(18) - anchor->y + (anchor->y - pageY) * ratio));
        } else {
            scrollX = static_cast<int>(std::lround(scrollX * ratio));
            scrollY = static_cast<int>(std::lround(scrollY * ratio));
        }
        LayoutPage();
    }

    bool HandleWheel(WPARAM wheel, LPARAM position) {
        POINT point{GET_X_LPARAM(position), GET_Y_LPARAM(position)};
        ScreenToClient(window, &point);
        if (!PtInRect(&viewport, point)) return false;
        if (GET_KEYSTATE_WPARAM(wheel) & MK_CONTROL) {
            wheelZoomDelta += GET_WHEEL_DELTA_WPARAM(wheel);
            const auto steps = wheelZoomDelta / WHEEL_DELTA;
            wheelZoomDelta %= WHEEL_DELTA;
            if (steps) SetZoom(ZoomPercent() + steps * ZoomStep, &point);
            return true;
        }
        wheelZoomDelta = 0;
        if (!(GetWindowLongPtrW(verticalScroll, GWL_STYLE) & WS_VISIBLE)) return false;
        scrollY -= MulDiv(GET_WHEEL_DELTA_WPARAM(wheel), Pixels(48), WHEEL_DELTA);
        LayoutPage();
        return true;
    }

    void SetPageScroll(HWND control, int& offset, int extent, int visible, bool needed,
                       int x, int y, int width, int height) const {
        if (!needed) {
            offset = 0;
            ShowWindow(control, SW_HIDE);
            return;
        }
        offset = std::clamp(offset, 0, std::max(0, extent - visible));
        SCROLLINFO info{sizeof(SCROLLINFO), SIF_RANGE | SIF_PAGE | SIF_POS,
                        0, extent - 1, static_cast<UINT>(visible), offset, 0};
        SetScrollInfo(control, SB_CTL, &info, TRUE);
        Place(control, x, y, width, height);
    }

    void ScrollPage(HWND control, WORD command) {
        SCROLLINFO info{sizeof(SCROLLINFO), SIF_ALL};
        if (!GetScrollInfo(control, SB_CTL, &info)) return;
        auto& offset = control == verticalScroll ? scrollY : scrollX;
        switch (command) {
        case SB_LINEUP: offset -= Pixels(32); break;
        case SB_LINEDOWN: offset += Pixels(32); break;
        case SB_PAGEUP: offset -= static_cast<int>(info.nPage); break;
        case SB_PAGEDOWN: offset += static_cast<int>(info.nPage); break;
        case SB_TOP: offset = 0; break;
        case SB_BOTTOM: offset = info.nMax; break;
        case SB_THUMBPOSITION:
        case SB_THUMBTRACK: offset = info.nTrackPos; break;
        default: return;
        }
        LayoutPage();
    }

    static void Raise(HWND child, int left, int top, int width, int height) {
        SetWindowPos(child, HWND_TOP, left, top, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    void PlaceCard(HWND card, int left, int top, int width, int height) const {
        const auto region = CreateRoundRectRgn(0, 0, width, height, Pixels(16), Pixels(16));
        if (region && !SetWindowRgn(card, region, TRUE)) DeleteObject(region);
        Raise(card, left, top, width, height);
    }

    void LayoutSearch(int windowWidth) const {
        if (!searchOpen) {
            for (const auto child : {searchPanel, searchBox, searchCount, searchPrevious, searchNext, searchClose, replaceBox, replaceCurrent})
                ShowWindow(child, SW_HIDE);
            return;
        }
        const auto width = std::min(Pixels(420), windowWidth - Pixels(36));
        const auto right = windowWidth - Pixels(18);
        const auto x = right - width;
        const auto y = RibbonBottom() + Pixels(10);
        PlaceCard(searchPanel, x, y, width, Pixels(replaceOpen ? 86 : 50));
        const auto inputWidth = width - Pixels(181);
        Raise(searchBox, x + Pixels(19), y + Pixels(14), inputWidth, Pixels(22));
        Raise(searchCount, right - Pixels(149), y + Pixels(14), Pixels(54), Pixels(22));
        Raise(searchPrevious, right - Pixels(92), y + Pixels(11), Pixels(26), Pixels(28));
        Raise(searchNext, right - Pixels(65), y + Pixels(11), Pixels(26), Pixels(28));
        Raise(searchClose, right - Pixels(37), y + Pixels(11), Pixels(26), Pixels(28));
        if (replaceOpen) {
            Raise(replaceBox, x + Pixels(19), y + Pixels(50), inputWidth, Pixels(22));
            Raise(replaceCurrent, right - Pixels(149), y + Pixels(47), Pixels(138), Pixels(28));
        } else {
            ShowWindow(replaceBox, SW_HIDE);
            ShowWindow(replaceCurrent, SW_HIDE);
        }
        InvalidateRect(searchPanel, nullptr, FALSE);
    }

    bool IsRenameControl(HWND control) const {
        return control && (control == renamePanel || control == renameLabel || control == renameBox ||
                           control == renameApply || control == renameCancel);
    }

    void LayoutRename(int windowWidth) const {
        if (!renameOpen) {
            for (const auto control : {renamePanel, renameLabel, renameBox, renameApply, renameCancel})
                ShowWindow(control, SW_HIDE);
            return;
        }
        RECT button{};
        GetWindowRect(titleButton, &button);
        MapWindowPoints(HWND_DESKTOP, window, reinterpret_cast<POINT*>(&button), 2);
        const int width = Pixels(324);
        const int x = std::clamp(static_cast<int>(button.left), Pixels(10), std::max(Pixels(10), windowWidth - width - Pixels(10)));
        const int y = HeaderBottom() + Pixels(3);
        const int padding = Pixels(16);
        const int contentRight = x + width - padding;
        const int buttonWidth = Pixels(96);
        const int buttonTop = y + Pixels(79);
        PlaceCard(renamePanel, x, y, width, Pixels(124));
        Raise(renameLabel, x + padding, y + Pixels(13), width - 2 * padding, Pixels(20));
        Raise(renameBox, x + padding + Pixels(8), y + Pixels(44), width - 2 * (padding + Pixels(8)), Pixels(18));
        Raise(renameCancel, contentRight - 2 * buttonWidth - Pixels(8), buttonTop, buttonWidth, Pixels(29));
        Raise(renameApply, contentRight - buttonWidth, buttonTop, buttonWidth, Pixels(29));
        InvalidateRect(renamePanel, nullptr, FALSE);
    }

    void OpenRename() {
        if (searchOpen) CloseSearch();
        renameOpen = true;
        RECT client{};
        GetClientRect(window, &client);
        SetWindowTextW(renameBox, documentTitle.c_str());
        LayoutRename(client.right);
        SetFocus(renameBox);
        SendMessageW(renameBox, EM_SETSEL, 0, -1);
        InvalidateRect(titleButton, nullptr, FALSE);
    }

    void CloseRename(bool restoreFocus) {
        renameOpen = false;
        if (restoreFocus) SetFocus(titleButton);
        LayoutRename(0);
        InvalidateRect(titleButton, nullptr, FALSE);
    }

    void ApplyRename() {
        wchar_t name[121]{};
        GetWindowTextW(renameBox, name, static_cast<int>(std::size(name)));
        const std::wstring value = name;
        const auto start = value.find_first_not_of(L" \t\r\n");
        if (start == std::wstring::npos) {
            MessageBeep(MB_ICONWARNING);
            SetFocus(renameBox);
            return;
        }
        const auto next = value.substr(start, value.find_last_not_of(L" \t\r\n") - start + 1);
        if (documentTitle != next) {
            documentTitle = next;
            SetWindowTextW(titleButton, documentTitle.c_str());
            RECT client{};
            GetClientRect(window, &client);
            LayoutHeader(client.right);
            ScheduleAutosave();
            SetStatus(L"Nombre del documento actualizado.");
        }
        CloseRename(true);
    }

    void PlaceEditor() {
        constexpr float margin = PaperMarginPoints;
        const auto x = static_cast<int>(std::lround(pageX + margin * scale));
        const auto y = static_cast<int>(std::lround(pageY + margin * scale));
        const auto width = std::max(1, static_cast<int>(std::lround((paper.width - 2 * margin) * scale)));
        const auto height = std::max(1, static_cast<int>(std::lround((paper.height - 2 * margin) * scale)));
        const RECT body{x, y, x + width, y + height};
        RECT visible{};
        IntersectRect(&visible, &viewport, &body);
        if (EqualRect(&visible, &body)) {
            SetWindowRgn(edit, nullptr, TRUE);
        } else {
            if (!IsRectEmpty(&visible)) OffsetRect(&visible, -x, -y);
            const auto region = CreateRectRgnIndirect(&visible);
            if (region && !SetWindowRgn(edit, region, TRUE)) DeleteObject(region);
        }
        MoveWindow(edit, x, y, width, height, TRUE);
        const auto zoom = std::max(16, static_cast<int>(std::lround(scale * 72000 / dpi)));
        if (editorZoom != zoom) {
            SendMessageW(edit, EM_SETZOOM, static_cast<WPARAM>(zoom), 1000);
            editorZoom = zoom;
        }
        SendMessageW(edit, EM_SETMARGINS, EC_LEFTMARGIN | EC_RIGHTMARGIN, 0);
    }

    int Smoke() {
        const auto original = EditorText();
        if (original.empty()) return 6;
        const auto end = static_cast<LONG>(original.find(L"\r\n"));
        if (end <= 0) return 7;
        RECT area{};
        GetClientRect(edit, &area);
        const auto hit = MAKELPARAM(area.right - 35, 5);
        SendMessageW(edit, WM_LBUTTONDOWN, MK_LBUTTON, hit);
        SendMessageW(edit, WM_LBUTTONUP, 0, hit);
        CHARRANGE selected{};
        SendMessageW(edit, EM_EXGETSEL, 0, reinterpret_cast<LPARAM>(&selected));
        if (selected.cpMin != end || selected.cpMax != end) return 8;

        const auto initialLines = SendMessageW(edit, EM_GETLINECOUNT, 0, 0);
        std::wstring addition;
        for (int word = 0; word < 32; ++word) addition += L" texto de prueba";
        SendMessageW(edit, EM_REPLACESEL, TRUE, reinterpret_cast<LPARAM>(addition.c_str()));
        auto wrapped = original;
        wrapped.insert(static_cast<size_t>(end), addition);
        if (SendMessageW(edit, EM_GETLINECOUNT, 0, 0) <= initialLines || EditorText() != wrapped || !Publish()) return 9;

        const auto splitPoint = end + static_cast<LONG>(addition.size());
        CHARRANGE insertion{splitPoint, splitPoint};
        SendMessageW(edit, EM_EXSETSEL, 0, reinterpret_cast<LPARAM>(&insertion));
        SendMessageW(edit, EM_STOPGROUPTYPING, 0, 0);
        SendMessageW(edit, EM_REPLACESEL, TRUE, reinterpret_cast<LPARAM>(L"\r\n"));
        auto split = wrapped;
        split.insert(static_cast<size_t>(end) + addition.size(), L"\r\n");
        if (EditorText() != split || !Publish()) return 10;
        SendMessageW(edit, EM_UNDO, 0, 0);
        if (EditorText() != wrapped || !Publish()) return 11;
        SendMessageW(edit, EM_REDO, 0, 0);
        if (EditorText() != split || !Publish()) return 12;

        CHARRANGE atStart{0, 0};
        SendMessageW(edit, EM_EXSETSEL, 0, reinterpret_cast<LPARAM>(&atStart));
        if (!HandleKey(VK_TAB, edit, false, false) || EditorText() != L"\t" + split || !Publish()) return 13;
        if (!HandleKey('Z', edit, true, false) || EditorText() != split || !Publish()) return 14;
        if (!HandleKey('Z', edit, true, true) || EditorText() != L"\t" + split || !Publish()) return 15;
        if (!HandleKey(VK_TAB, edit, true, false) || EditorText() != L"\t\t" + split ||
            !HandleKey('Z', edit, true, false) || EditorText() != L"\t" + split) return 47;
        if (!HandleKey('A', edit, true, false)) return 48;
        CHARRANGE all{};
        SendMessageW(edit, EM_EXGETSEL, 0, reinterpret_cast<LPARAM>(&all));
        GETTEXTLENGTHEX selectionLength{GTL_PRECISE | GTL_NUMCHARS, 1200};
        const auto documentLength = SendMessageW(edit, EM_GETTEXTLENGTHEX, reinterpret_cast<WPARAM>(&selectionLength), 0);
        if (all.cpMin != 0 || all.cpMax != documentLength) return 49;
        SendMessageW(edit, EM_EXSETSEL, 0, reinterpret_cast<LPARAM>(&atStart));

        const size_t expectedTabs = tabs.size();
        LayoutRibbon(Pixels(1100));
        if (shownTabs != expectedTabs || shownGroups != Tabs[0].groups.size()) return 16;
        LayoutRibbon(Pixels(480));
        if (shownTabs >= expectedTabs || shownGroups >= Tabs[0].groups.size()) return 17;
        Invoke(Insert);
        if (activeTab != 1 || !IsWindowEnabled(buttons[ActionIndex(Symbol)]) ||
            !IsWindowEnabled(buttons[ActionIndex(Table)]) || Enabled(Actions[ActionIndex(Table)])) return 18;
        PopupRows testRows;
        const auto tables = MakeGroupMenu(InsertGroups[1], testRows);
        const auto tableOptions = GetSubMenu(tables, 1);
        const bool tableMenuValid = tableOptions && GetMenuItemCount(tableOptions) == std::size(TableOptions) + 2 &&
            (GetMenuState(tableOptions, 2, MF_BYPOSITION) & MF_GRAYED);
        if (tables) DestroyMenu(tables);
        if (!tableMenuValid) return 63;
        const auto zoomMenu = MakeCommandMenu(ZoomChoices, testRows, L"Zoom");
        const bool zoomMenuValid = zoomMenu && GetMenuItemID(zoomMenu, 1) == ZoomActual &&
            !(GetMenuState(zoomMenu, FitWidth, MF_BYCOMMAND) & MF_GRAYED);
        if (zoomMenu) DestroyMenu(zoomMenu);
        if (!zoomMenuValid) return 64;
        const auto symbolsMenu = MakeCommandMenu(Symbols, testRows, L"S\u00edmbolo");
        const auto greek = GetSubMenu(symbolsMenu, 2);
        constexpr UINT stateMask = MIIM_DATA | MIIM_STATE;
        MENUITEMINFOW pi{sizeof(MENUITEMINFOW), stateMask};
        const bool greekMenuValid = greek && GetMenuItemInfoW(greek, SymbolPi, FALSE, &pi) &&
            !(pi.fState & MFS_DISABLED) && pi.dwItemData &&
            reinterpret_cast<const PopupRow*>(pi.dwItemData)->accessible.cchWText == 2 &&
            HIWORD(MatchPopupLetter(L'p', greek)) == MNC_SELECT;
        if (symbolsMenu) DestroyMenu(symbolsMenu);
        if (!greekMenuValid) return 67;
        const auto dateMenu = MakeCommandMenu(Dates, testRows, L"Fecha y hora");
        MENUITEMINFOW date{sizeof(MENUITEMINFOW), MIIM_DATA};
        const bool datePreview = dateMenu && GetMenuItemInfoW(dateMenu, DateIso, FALSE, &date) && date.dwItemData &&
            reinterpret_cast<const PopupRow*>(date.dwItemData)->detail.size() == 10;
        if (dateMenu) DestroyMenu(dateMenu);
        if (!datePreview) return 68;
        Invoke(SymbolPi);
        if (EditorText() != L"\u03c0\t" + split) return 65;
        Invoke(Undo);
        if (EditorText() != L"\t" + split) return 66;
        LayoutRibbon(Pixels(1920));
        if (shownGroups != std::size(InsertGroups)) return 56;
        for (size_t index = 0; index < shownGroups; ++index)
            if (slots[index].direct != InsertGroups[index].commands.size()) return 57;
        for (const int width : {Pixels(960), Pixels(800)}) {
            LayoutRibbon(width);
            if (shownGroups != std::size(InsertGroups)) return 58;
            bool hasStackedGroup = false;
            for (size_t index = 0; index < shownGroups; ++index) {
                const auto& group = InsertGroups[index];
                const auto& slot = slots[index];
                if (slot.x + slot.width > width - Pixels(18)) return 59;
                hasStackedGroup |= slot.stacked && slot.direct > 1;
                if (slot.direct == group.commands.size()) continue;
                const auto menu = MakeGroupMenu(group, testRows, slot.direct);
                const auto itemCount = GetMenuItemCount(menu);
                if (menu) DestroyMenu(menu);
                if (itemCount != static_cast<int>(group.commands.size() - slot.direct + 1)) return 60;
            }
            if (!hasStackedGroup) return 61;
        }
        Invoke(Design);
        LayoutRibbon(Pixels(800));
        if (shownGroups != std::size(DesignGroups) ||
            !(GetWindowLongPtrW(buttons[ActionIndex(PageBorders)], GWL_STYLE) & WS_VISIBLE)) return 62;
        Invoke(Insert);
        Invoke(Fold);
        if (CommandsVisible()) return 19;
        Invoke(Insert);
        if (!temporary || !CommandsVisible()) return 20;
        Invoke(Fold);
        if (temporary || collapsed) return 21;
        CHARFORMAT2W fontBefore{sizeof(CHARFORMAT2W)}, fontAfter{sizeof(CHARFORMAT2W)};
        SendMessageW(edit, EM_GETCHARFORMAT, SCF_DEFAULT, reinterpret_cast<LPARAM>(&fontBefore));
        const auto fitScale = scale;
        const auto visualLines = SendMessageW(edit, EM_GETLINECOUNT, 0, 0);
        RECT fitBody{}, zoomedBody{};
        GetWindowRect(edit, &fitBody);
        Invoke(ZoomIn);
        GetWindowRect(edit, &zoomedBody);
        if (scale <= fitScale || zoomedBody.right - zoomedBody.left <= fitBody.right - fitBody.left ||
            zoomedBody.bottom - zoomedBody.top <= fitBody.bottom - fitBody.top ||
            !(GetWindowLongPtrW(verticalScroll, GWL_STYLE) & WS_VISIBLE)) return 31;
        const auto beforeScroll = pageY;
        SendMessageW(window, WM_VSCROLL, SB_LINEDOWN, reinterpret_cast<LPARAM>(verticalScroll));
        if (pageY >= beforeScroll || EditorText() != L"\t" + split) return 32;
        SendMessageW(edit, EM_GETCHARFORMAT, SCF_DEFAULT, reinterpret_cast<LPARAM>(&fontAfter));
        if (!(fontBefore.dwMask & CFM_SIZE) || fontBefore.yHeight != fontAfter.yHeight ||
            SendMessageW(edit, EM_GETLINECOUNT, 0, 0) != visualLines) return 35;
        const auto beforeWheel = ZoomPercent();
        POINT cursor{viewport.right / 2, viewport.top + Pixels(60)};
        ClientToScreen(window, &cursor);
        if (!HandleWheel(MAKEWPARAM(MK_CONTROL, WHEEL_DELTA), MAKELPARAM(cursor.x, cursor.y)) ||
            ZoomPercent() != beforeWheel + ZoomStep) return 36;
        const auto afterZoom = ZoomPercent();
        const auto visiblePageY = pageY;
        if (!HandleWheel(MAKEWPARAM(0, -WHEEL_DELTA), MAKELPARAM(cursor.x, cursor.y)) ||
            ZoomPercent() != afterZoom || pageY >= visiblePageY) return 39;
        SendMessageW(zoomSlider, TBM_SETPOS, TRUE, 100);
        SendMessageW(window, WM_HSCROLL, TB_THUMBTRACK, reinterpret_cast<LPARAM>(zoomSlider));
        if (ZoomPercent() != 100 || !ZoomChoiceSelected(ZoomActual) ||
            ZoomChoiceSelected(FitPage)) return 37;
        Invoke(FitPage);
        if (scale != fitScale || scrollX || scrollY) return 33;
        if ((GetWindowLongPtrW(window, GWL_STYLE) & WS_OVERLAPPEDWINDOW) != WS_OVERLAPPEDWINDOW ||
            !GetClassLongPtrW(window, GCLP_HICONSM)) return 34;
        RECT beforeSearch{}, withSearch{};
        GetWindowRect(edit, &beforeSearch);
        if (NextFocusZone(edit, false) != zoomSlider || NextFocusZone(edit, true) != ActiveTabButton()) return 50;
        if (!HandleKey('F', edit, true, false)) return 51;
        if (NextFocusZone(edit, false) != searchBox || NextFocusZone(searchBox, false) != zoomSlider ||
            NextFocusZone(zoomSlider, true) != searchBox ||
            HandleKey('Z', searchBox, true, false)) return 52;
        GetWindowRect(edit, &withSearch);
        if (!EqualRect(&beforeSearch, &withSearch)) return 24;
        SetWindowTextW(searchBox, L"texto de prueba");
        if (searchMatches.size() != 32) return 25;
        const auto startMatch = selectedMatch;
        if (!HandleKey(VK_F3, searchBox, false, false) ||
            selectedMatch != (startMatch + 1) % searchMatches.size()) return 26;
        if (!HandleKey(VK_F3, searchBox, false, true)) return 53;
        if (selectedMatch != startMatch) return 27;
        SetWindowTextW(searchBox, L"tabuladores");
        Invoke(SearchNext);
        CHARRANGE found{};
        SendMessageW(edit, EM_EXGETSEL, 0, reinterpret_cast<LPARAM>(&found));
        if (!searchOpen || found.cpMax - found.cpMin != lstrlenW(L"tabuladores")) return 22;
        Invoke(SearchClose);
        if (searchOpen) return 23;
        Invoke(Replace);
        SetWindowTextW(searchBox, L"tabuladores");
        SetWindowTextW(replaceBox, L"TABULACIONES");
        Invoke(ReplaceCurrent);
        if (EditorText().find(L"TABULACIONES") == std::wstring::npos || !searchMatches.empty()) return 28;
        Invoke(Undo);
        if (EditorText().find(L"tabuladores") == std::wstring::npos) return 29;
        Invoke(SearchClose);
        const auto autosaveBeforeHover = autosave;
        SendMessageW(autosaveButton, WM_MOUSEMOVE, 0, MAKELPARAM(4, 4));
        if (hoverButton != autosaveButton || autosave != autosaveBeforeHover) return 43;
        SendMessageW(autosaveButton, WM_MOUSELEAVE, 0, 0);
        if (hoverButton) return 44;
        Invoke(Autosave);
        if (autosave == autosaveBeforeHover) return 45;
        Invoke(Autosave);
        if (autosave != autosaveBeforeHover) return 46;
        const auto oldTitle = documentTitle;
        projectDirty = false;
        Invoke(RenameDocument);
        SetWindowTextW(renameBox, L"Descartar nombre");
        if (HandleKey('Z', renameBox, true, false)) return 54;
        if (!HandleKey(VK_ESCAPE, renameBox, false, false)) return 55;
        if (renameOpen || documentTitle != oldTitle || projectDirty) return 40;
        Invoke(RenameDocument);
        SetWindowTextW(renameBox, L"   ");
        Invoke(RenameApply);
        if (!renameOpen || documentTitle != oldTitle) return 41;
        SetWindowTextW(renameBox, L" Informe de prueba ");
        Invoke(RenameApply);
        if (renameOpen || documentTitle != L"Informe de prueba" || !projectDirty) return 42;
        return 0;
    }

    void Paint() {
        PAINTSTRUCT paint{};
        BeginPaint(window, &paint);
        RECT client{};
        GetClientRect(window, &client);
        if (!target && client.right > 0 && client.bottom > 0) {
            factory->CreateHwndRenderTarget(D2D1::RenderTargetProperties(D2D1_RENDER_TARGET_TYPE_DEFAULT,
                D2D1::PixelFormat(), 96, 96), D2D1::HwndRenderTargetProperties(window,
                D2D1::SizeU(static_cast<UINT32>(client.right), static_cast<UINT32>(client.bottom))), &target);
        }
        if (target) {
            target->BeginDraw();
            target->Clear(D2D1::ColorF(theme.workspace));
            ComPtr<ID2D1SolidColorBrush> brush;
            if (SUCCEEDED(target->CreateSolidColorBrush(D2D1::ColorF(theme.tabBar), &brush))) {
                target->FillRectangle(D2D1::RectF(0, 0, static_cast<float>(client.right),
                    static_cast<float>(HeaderBottom() + Pixels(43))), brush.Get());
                brush->SetColor(D2D1::ColorF(theme.border));
                const auto track = D2D1::RectF(static_cast<float>(modeTrack.left), static_cast<float>(modeTrack.top),
                    static_cast<float>(modeTrack.right), static_cast<float>(modeTrack.bottom));
                const auto radius = static_cast<float>(Pixels(10));
                target->FillRoundedRectangle(D2D1::RoundedRect(track, radius, radius), brush.Get());
                brush->SetColor(D2D1::ColorF(theme.tabBar));
                const float footer = static_cast<float>(client.bottom - Pixels(33));
                target->FillRectangle(D2D1::RectF(0, footer, static_cast<float>(client.right),
                    static_cast<float>(client.bottom)), brush.Get());
                brush->SetColor(D2D1::ColorF(theme.border));
                target->DrawLine(D2D1::Point2F(0, footer), D2D1::Point2F(static_cast<float>(client.right), footer), brush.Get());
                const auto headerBottom = static_cast<float>(HeaderBottom());
                target->DrawLine(D2D1::Point2F(0, headerBottom), D2D1::Point2F(static_cast<float>(client.right), headerBottom), brush.Get());
                if (CommandsVisible()) {
                    brush->SetColor(D2D1::ColorF(theme.ribbon));
                    target->FillRectangle(D2D1::RectF(0, static_cast<float>(HeaderBottom() + Pixels(43)),
                        static_cast<float>(client.right), static_cast<float>(RibbonBottom())), brush.Get());
                }
                const float bandBottom = static_cast<float>(RibbonBottom());
                brush->SetColor(D2D1::ColorF(theme.border));
                target->DrawLine(D2D1::Point2F(0, bandBottom),
                                 D2D1::Point2F(static_cast<float>(client.right), bandBottom), brush.Get());
                if (CommandsVisible()) DrawRibbonGroups(brush.Get());
                if (documentPositioned) {
                    target->PushAxisAlignedClip(D2D1::RectF(0, bandBottom, static_cast<float>(viewport.right), static_cast<float>(viewport.bottom)),
                                                D2D1_ANTIALIAS_MODE_ALIASED);
                    DrawPage(brush.Get());
                    target->PopAxisAlignedClip();
                }
            }
            if (FAILED(target->EndDraw())) target.Reset();
        }
        EndPaint(window, &paint);
    }

    void DrawRibbonGroups(ID2D1SolidColorBrush* brush) {
        if (!groupFormat) return;
        for (size_t index = 0; index < shownGroups; ++index) {
            const auto& slot = slots[index];
            const auto left = static_cast<float>(slot.x);
            const auto right = static_cast<float>(slot.x + slot.width);
            if (index + 1 < shownGroups) {
                const auto divider = right + static_cast<float>(GroupSpace()) / 2;
                brush->SetColor(D2D1::ColorF(theme.border));
                target->DrawLine(D2D1::Point2F(divider, static_cast<float>(HeaderBottom() + Pixels(53))),
                                 D2D1::Point2F(divider, static_cast<float>(HeaderBottom() + Pixels(124))), brush);
            }
            if (!slot.direct) continue;
            brush->SetColor(D2D1::ColorF(theme.muted));
            const auto label = Tabs[activeTab].groups[index].label;
            target->DrawText(label, lstrlenW(label), groupFormat.Get(), D2D1::RectF(left,
                static_cast<float>(HeaderBottom() + Pixels(Tabs[activeTab].groups[index].layout == GroupLayout::Tiles ? 113 : 107)), right, static_cast<float>(HeaderBottom() + Pixels(124))), brush);
        }
    }

    void DrawPage(ID2D1SolidColorBrush* brush) {
        target->SetTransform(D2D1::Matrix3x2F::Scale(scale, scale) *
                             D2D1::Matrix3x2F::Translation(pageX, pageY));
        const auto sheet = D2D1::RectF(0, 0, paper.width, paper.height);
        brush->SetColor(D2D1::ColorF(theme.border, 0.48f));
        target->FillRectangle(D2D1::RectF(3 / scale, 4 / scale, paper.width + 3 / scale,
                                          paper.height + 4 / scale), brush);
        brush->SetColor(D2D1::ColorF(0xFFFFFF));
        target->FillRectangle(sheet, brush);
        brush->SetColor(D2D1::ColorF(theme.border));
        target->DrawRectangle(sheet, brush, 1 / scale);
        target->SetTransform(D2D1::Matrix3x2F::Identity());
    }

    static void InsertTab(HWND editor) {
        SendMessageW(editor, EM_STOPGROUPTYPING, 0, 0);
        SendMessageW(editor, EM_REPLACESEL, TRUE, reinterpret_cast<LPARAM>(L"\t"));
        SendMessageW(editor, EM_STOPGROUPTYPING, 0, 0);
    }

    static bool IsZoomKey(WPARAM key, wchar_t character, bool shift) {
        const auto binding = VkKeyScanExW(character, GetKeyboardLayout(0));
        if (binding == -1 || key != LOBYTE(binding)) return false;
        return (HIBYTE(binding) & 1) == shift;
    }

    bool IsSearchControl(HWND focus) const {
        return searchOpen && focus && (focus == searchBox || focus == searchPrevious || focus == searchNext ||
               focus == searchClose || focus == replaceBox || focus == replaceCurrent);
    }

    HWND NextFocusZone(HWND focus, bool backwards) const {
        const bool footer = focus == zoomOut || focus == zoomIn || focus == zoomSlider || focus == zoomOptions;
        if (backwards) {
            if (focus == edit) return ActiveTabButton();
            if (IsSearchControl(focus)) return edit;
            if (footer) return searchOpen ? searchBox : edit;
            return zoomSlider;
        }
        if (focus == edit) return searchOpen ? searchBox : zoomSlider;
        if (IsSearchControl(focus)) return zoomSlider;
        if (footer) return ActiveTabButton();
        return edit;
    }

    bool MoveRibbonTab(HWND focus, WPARAM key) {
        if (key != VK_LEFT && key != VK_RIGHT && key != VK_HOME && key != VK_END) return false;
        const bool overflow = shownTabs < tabs.size();
        const auto found = std::ranges::find(tabs, focus);
        if (found == tabs.end() && focus != overflowTabs) return false;
        const auto count = shownTabs + (overflow ? 1 : 0);
        if (!count) return false;
        const auto current = focus == overflowTabs ? shownTabs : static_cast<size_t>(found - tabs.begin());
        const auto next = key == VK_HOME ? 0 : key == VK_END ? count - 1 :
            (current + (key == VK_LEFT ? count - 1 : 1)) % count;
        if (next == shownTabs) SetFocus(overflowTabs);
        else {
            if (next != activeTab) SelectTab(next);
            SetFocus(tabs[next]);
        }
        return true;
    }

    bool HandleKey(WPARAM key, HWND focus, bool control, bool shift) {
        if (renameOpen) {
            if (key == VK_ESCAPE) { CloseRename(true); return true; }
            if (!control && key == VK_RETURN && IsRenameControl(focus)) {
                if (focus == renameCancel) CloseRename(true);
                else ApplyRename();
                return true;
            }
            if (!control && key == VK_TAB && IsRenameControl(focus)) {
                const std::array controls{renameBox, renameCancel, renameApply};
                const auto index = std::ranges::find(controls, focus) - controls.begin();
                SetFocus(controls[(index + (shift ? 2 : 1)) % controls.size()]);
                return true;
            }
        }
        if (control && !shift) {
            if (key == 'S') { Invoke(Save); return true; }
            if (key == 'F' || key == 'H') { OpenSearch(key == 'H'); return true; }
        }
        if (!control && !shift && key == VK_F12) {
            PersistProject(SaveMode::SaveAs);
            return true;
        }
        if (!control && key == VK_F6) {
            if (renameOpen) CloseRename(false);
            SetFocus(NextFocusZone(focus, shift));
            return true;
        }
        if (!control && searchOpen) {
            if (key == VK_ESCAPE) { CloseSearch(); return true; }
            if (key == VK_F3 || (key == VK_RETURN && focus == searchBox)) {
                MoveSearch(shift);
                return true;
            }
            if (key == VK_RETURN && focus == replaceBox) {
                ReplaceMatch();
                return true;
            }
            if (IsSearchControl(focus)) return false;
        }
        if (!control && key == VK_ESCAPE && temporary) {
            temporary = false;
            SetWindowTextW(foldButton, L"Expandir cinta");
            SetFocus(edit);
            Layout();
            return true;
        }
        if (!control && !shift && MoveRibbonTab(focus, key)) return true;
        if (focus != edit) return false;
        if (key == VK_TAB && !shift) {
            InsertTab(edit);
            return true;
        }
        if (!control) return false;
        if (key == 'Z') { Invoke(shift ? Redo : Undo); return true; }
        if (key == 'Y' && !shift) { Invoke(Redo); return true; }
        if (key == 'A' && !shift) { Invoke(SelectAll); return true; }
        if (key == 'V' && shift) { Invoke(Paste); return true; }
        if (key == VK_ADD || IsZoomKey(key, L'+', shift)) { Invoke(ZoomIn); return true; }
        if (key == VK_SUBTRACT || IsZoomKey(key, L'-', shift)) { Invoke(ZoomOut); return true; }
        if (!shift && (key == '0' || key == VK_NUMPAD0)) { SetZoom(100); return true; }
        return false;
    }

    void SelectTab(size_t index) {
        if (collapsed) temporary = index != activeTab || !temporary;
        activeTab = index;
        SetWindowTextW(foldButton, temporary ? L"Fijar cinta" : collapsed ? L"Expandir cinta" : L"Contraer cinta");
        Layout();
    }

    static bool UseSystemPopupRows() {
        HIGHCONTRASTW contrast{sizeof(HIGHCONTRASTW)};
        BOOL reader = FALSE;
        SystemParametersInfoW(SPI_GETSCREENREADER, 0, &reader, 0);
        return reader || (SystemParametersInfoW(SPI_GETHIGHCONTRAST, sizeof(contrast), &contrast, 0) &&
                          (contrast.dwFlags & HCF_HIGHCONTRASTON));
    }

    bool AddPopupRow(HMENU menu, PopupRows& rows, const wchar_t* label, WORD command,
                     UINT state = MFS_ENABLED, HMENU child = nullptr, Id artwork = NoCommand,
                     const wchar_t* detail = nullptr, PopupRowKind kind = PopupRowKind::Command,
                     wchar_t symbol = 0) const {
        auto& row = rows.emplace_back(label, detail, artwork, symbol, kind);
        MENUITEMINFOW info{sizeof(MENUITEMINFOW)};
        info.fMask = MIIM_FTYPE | MIIM_STATE | MIIM_ID | MIIM_DATA | MIIM_STRING;
        info.fType = UseSystemPopupRows() ? MFT_STRING : MFT_OWNERDRAW;
        info.fState = state;
        info.wID = command;
        info.dwItemData = reinterpret_cast<ULONG_PTR>(&row);
        info.dwTypeData = row.label.data();
        if (child) {
            info.fMask |= MIIM_SUBMENU;
            info.hSubMenu = child;
        }
        const auto count = GetMenuItemCount(menu);
        return count >= 0 && InsertMenuItemW(menu, static_cast<UINT>(count), TRUE, &info) != FALSE;
    }

    void MeasurePopupRow(MEASUREITEMSTRUCT& item) const {
        const auto& row = *reinterpret_cast<const PopupRow*>(item.itemData);
        const auto dc = GetDC(window);
        SIZE label{}, detail{};
        if (dc) {
            auto previous = SelectObject(dc, row.kind == PopupRowKind::Command ? uiFont : titleFont);
            GetTextExtentPoint32W(dc, row.label.c_str(), static_cast<int>(row.label.size()), &label);
            SelectObject(dc, groupLabelFont);
            GetTextExtentPoint32W(dc, row.detail.c_str(), static_cast<int>(row.detail.size()), &detail);
            SelectObject(dc, previous);
            ReleaseDC(window, dc);
        }
        item.itemWidth = static_cast<UINT>(std::max(Pixels(206), static_cast<int>(std::max(label.cx, detail.cx)) + Pixels(59)));
        item.itemHeight = static_cast<UINT>(Pixels(row.kind == PopupRowKind::Section ? 25 :
            row.detail.empty() ? 32 : 46));
    }

    void DrawPopupRow(const DRAWITEMSTRUCT& item) const {
        const auto& row = *reinterpret_cast<const PopupRow*>(item.itemData);
        const bool disabled = (item.itemState & (ODS_DISABLED | ODS_GRAYED)) != 0;
        const auto dc = item.hDC;
        const auto saved = SaveDC(dc);
        auto bounds = item.rcItem;
        FillRect(dc, &bounds, cardBrush);
        SetBkMode(dc, TRANSPARENT);
        if (row.kind != PopupRowKind::Command) {
            SelectObject(dc, row.kind == PopupRowKind::Title ? titleFont : groupLabelFont);
            SetTextColor(dc, Palette::Gdi(row.kind == PopupRowKind::Title ? theme.ink : theme.muted));
            SelectObject(dc, GetStockObject(DC_PEN));
            SetDCPenColor(dc, Palette::Gdi(theme.border));
            const auto line = row.kind == PopupRowKind::Title ? bounds.bottom - 1 : bounds.top;
            MoveToEx(dc, bounds.left + Pixels(9), line, nullptr);
            LineTo(dc, bounds.right - Pixels(9), line);
            bounds.left += Pixels(13);
            bounds.right -= Pixels(13);
            DrawTextW(dc, row.label.c_str(), -1, &bounds, DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX);
        } else {
            if (!disabled && (item.itemState & ODS_SELECTED)) {
                auto highlight = bounds;
                InflateRect(&highlight, -Pixels(4), -Pixels(2));
                DrawRounded(dc, highlight, Pixels(9), theme.hover, &theme.hover);
            }
            auto icon = bounds;
            icon.left += Pixels(7);
            icon.right = icon.left + Pixels(24);
            const bool check = (item.itemState & ODS_CHECKED) != 0;
            SetTextColor(dc, Palette::Gdi(check ? theme.accent : disabled ? theme.muted : theme.ink));
            if (check) DrawArtwork(dc, icon, RenameApply, 16, IconTone::Blue, disabled, true);
            else {
                auto tone = row.symbol ? IconTone::Violet : IconTone::Blue;
                for (const auto& group : Tabs[activeTab].groups) {
                    if (std::ranges::find(group.commands, row.icon) != group.commands.end()) {
                        tone = group.tone;
                        break;
                    }
                }
                DrawArtwork(dc, icon, row.icon, 16, tone, disabled);
            }
            auto text = bounds;
            text.left += Pixels(39);
            text.right -= Pixels(row.symbol ? 46 : 19);
            if (row.symbol) {
                auto literal = bounds;
                literal.left = text.right;
                literal.right -= Pixels(12);
                SelectObject(dc, uiFont);
                DrawTextW(dc, &row.symbol, 1, &literal, DT_RIGHT | DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX);
            }
            if (!row.detail.empty()) text.bottom = text.top + Pixels(27);
            SelectObject(dc, uiFont);
            SetTextColor(dc, Palette::Gdi(disabled ? theme.muted : theme.ink));
            DrawTextW(dc, row.label.c_str(), -1, &text, DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX | DT_END_ELLIPSIS);
            if (!row.detail.empty()) {
                text.top = text.bottom - Pixels(5);
                text.bottom = bounds.bottom - Pixels(3);
                SelectObject(dc, groupLabelFont);
                SetTextColor(dc, Palette::Gdi(theme.muted));
                DrawTextW(dc, row.detail.c_str(), -1, &text, DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX | DT_END_ELLIPSIS);
            }
        }
        RestoreDC(dc, saved);
    }

    static LRESULT MatchPopupLetter(wchar_t letter, HMENU menu) {
        const auto count = GetMenuItemCount(menu);
        int first = -1;
        bool afterHighlighted = false;
        for (int i = 0; i < count; ++i) {
            MENUITEMINFOW info{sizeof(MENUITEMINFOW), MIIM_DATA | MIIM_STATE};
            if (!GetMenuItemInfoW(menu, static_cast<UINT>(i), TRUE, &info)) continue;
            if (info.fState & MFS_HILITE) afterHighlighted = true;
            if ((info.fState & MFS_DISABLED) || !info.dwItemData) continue;
            const auto& row = *reinterpret_cast<const PopupRow*>(info.dwItemData);
            if (row.label.empty() || CompareStringOrdinal(&letter, 1, row.label.c_str(), 1, TRUE) != CSTR_EQUAL) continue;
            if (afterHighlighted && !(info.fState & MFS_HILITE)) return MAKELRESULT(i, MNC_SELECT);
            if (first < 0) first = i;
        }
        return first >= 0 ? MAKELRESULT(first, MNC_SELECT) : MAKELRESULT(0, MNC_IGNORE);
    }

    WORD Choose(HMENU menu, HWND anchor, bool above = false) const {
        RECT bounds{}, windowBounds{};
        GetWindowRect(anchor, &bounds);
        GetWindowRect(window, &windowBounds);
        const bool alignRight = above || bounds.left >= windowBounds.right - Pixels(260);
        const UINT alignment = (alignRight ? TPM_RIGHTALIGN : TPM_LEFTALIGN) |
                               (above ? TPM_BOTTOMALIGN : TPM_TOPALIGN);
        TPMPARAMS placement{sizeof(TPMPARAMS), bounds};
        const auto command = TrackPopupMenuEx(menu, alignment | TPM_RETURNCMD,
            alignRight ? bounds.right : bounds.left, above ? bounds.top : bounds.bottom + Pixels(2), window, &placement);
        DestroyMenu(menu);
        return static_cast<WORD>(command);
    }

    bool ZoomChoiceSelected(UINT command) const {
        return (command == FitPage && !manualZoom && !fitWidth) ||
               (command == FitWidth && !manualZoom && fitWidth) ||
               (command == ZoomActual && manualZoom == 100);
    }

    HMENU MakeCommandMenu(std::span<const MenuItem> options, PopupRows& rows, const wchar_t* title) const {
        const auto menu = CreatePopupMenu();
        if (!menu) return nullptr;
        AddPopupRow(menu, rows, title, NoCommand, MFS_DISABLED, nullptr, NoCommand, nullptr, PopupRowKind::Title);
        bool pendingIntroduced = false;
        auto list = menu;
        for (const auto& option : options) {
            if (option.section) {
                const auto category = CreatePopupMenu();
                if (category && AddPopupRow(menu, rows, option.section, NoCommand, MFS_ENABLED, category)) {
                    list = category;
                    AddPopupRow(list, rows, option.section, NoCommand, MFS_DISABLED, nullptr, NoCommand, nullptr, PopupRowKind::Title);
                } else {
                    if (category) DestroyMenu(category);
                    list = menu;
                }
            }
            if (option.command == NoCommand && !pendingIntroduced) {
                AddPopupRow(list, rows, L"Pendiente de integraci\u00f3n", NoCommand, MFS_DISABLED, nullptr, NoCommand, nullptr,
                            PopupRowKind::Section);
                pendingIntroduced = true;
            }
            UINT state = option.command == NoCommand ? MFS_DISABLED : MFS_ENABLED;
            if (ZoomChoiceSelected(option.command)) state |= MFS_CHECKED;
            const bool date = option.command >= DateShort && option.command <= TimeLocal;
            const auto example = date ? DateOrTimeValue(option.command) : std::wstring{};
            AddPopupRow(list, rows, option.label, option.command, state, nullptr, option.command,
                        example.empty() ? option.detail : example.c_str(), PopupRowKind::Command, option.symbol);
        }
        return menu;
    }

    HMENU MakeGroupMenu(const Group& group, PopupRows& rows, size_t first = 0) const {
        const auto menu = CreatePopupMenu();
        if (!menu) return nullptr;
        AddPopupRow(menu, rows, group.label, NoCommand, MFS_DISABLED, nullptr, NoCommand, nullptr, PopupRowKind::Title);
        for (const auto id : group.commands.subspan(first)) {
            const auto& action = Actions[ActionIndex(id)];
            const auto submenu = action.options.empty() ? nullptr : MakeCommandMenu(action.options, rows, action.label);
            const UINT state = submenu || Enabled(action) ? MFS_ENABLED : MFS_DISABLED;
            if (!AddPopupRow(menu, rows, action.label, id, state, submenu, id) && submenu)
                DestroyMenu(submenu);
        }
        return menu;
    }

    void ChooseTab() {
        PopupRows rows;
        const auto menu = CreatePopupMenu();
        if (!menu) return;
        AddPopupRow(menu, rows, L"Pesta\u00f1as", NoCommand, MFS_DISABLED, nullptr, NoCommand, nullptr, PopupRowKind::Title);
        for (size_t index = shownTabs; index < tabs.size(); ++index)
            AddPopupRow(menu, rows, Tabs[index].label, Tabs[index].id, index == activeTab ? MFS_CHECKED : MFS_ENABLED);
        const auto command = Choose(menu, overflowTabs);
        if (command) { Invoke(command); SetFocus(ActiveTabButton()); }
    }

    void ChooseGroup(size_t index) {
        PopupRows rows;
        const auto menu = MakeGroupMenu(Tabs[activeTab].groups[index], rows, slots[index].direct);
        if (!menu) return;
        const auto command = Choose(menu, groupButtons[index]);
        if (command) Invoke(command);
    }

    void ChooseOverflowGroup() {
        PopupRows rows;
        const auto menu = CreatePopupMenu();
        if (!menu) return;
        AddPopupRow(menu, rows, L"M\u00e1s grupos", NoCommand, MFS_DISABLED, nullptr, NoCommand, nullptr, PopupRowKind::Title);
        const auto groups = Tabs[activeTab].groups;
        for (size_t index = shownGroups; index < groups.size(); ++index) {
            if (const auto child = MakeGroupMenu(groups[index], rows))
                if (!AddPopupRow(menu, rows, groups[index].label, NoCommand, MFS_ENABLED, child)) DestroyMenu(child);
        }
        const auto command = Choose(menu, overflowGroups);
        if (command) Invoke(command);
    }

    void InsertText(const wchar_t* value) const {
        SendMessageW(edit, EM_STOPGROUPTYPING, 0, 0);
        SendMessageW(edit, EM_REPLACESEL, TRUE, reinterpret_cast<LPARAM>(value));
        SendMessageW(edit, EM_STOPGROUPTYPING, 0, 0);
        SetFocus(edit);
    }

    std::wstring DateOrTimeValue(WORD command) const {
        wchar_t value[96]{};
        if (command == TimeLocal) {
            GetTimeFormatEx(LOCALE_NAME_USER_DEFAULT, TIME_NOSECONDS, nullptr, nullptr,
                            value, static_cast<int>(std::size(value)));
            return value;
        }
        const bool iso = command == DateIso;
        const auto flags = iso ? 0 : command == DateLong ? DATE_LONGDATE : DATE_SHORTDATE;
        const auto locale = iso ? LOCALE_NAME_INVARIANT : LOCALE_NAME_USER_DEFAULT;
        GetDateFormatEx(locale, flags, nullptr, iso ? L"yyyy-MM-dd" : nullptr, value, static_cast<int>(std::size(value)), nullptr);
        return value;
    }

    void OpenSearch(bool replace = false) {
        if (renameOpen) CloseRename(false);
        searchOpen = true;
        replaceOpen = replace;
        RECT client{};
        GetClientRect(window, &client);
        LayoutSearch(static_cast<int>(client.right));
        SetFocus(searchBox);
        SendMessageW(searchBox, EM_SETSEL, 0, -1);
        RefreshSearch();
    }

    void CloseSearch() {
        searchOpen = false;
        replaceOpen = false;
        searchMatches.clear();
        SetFocus(edit);
        LayoutSearch(0);
    }

    void RefreshSearch(bool highlight = true) {
        wchar_t term[256]{};
        searchMatches.clear();
        if (GetWindowTextW(searchBox, term, static_cast<int>(std::size(term)))) {
            FINDTEXTEXW query{{0, -1}, term, {}};
            while (SendMessageW(edit, EM_FINDTEXTEXW, FR_DOWN, reinterpret_cast<LPARAM>(&query)) >= 0) {
                if (query.chrgText.cpMax <= query.chrg.cpMin) break;
                searchMatches.push_back(query.chrgText);
                query.chrg.cpMin = query.chrgText.cpMax;
            }
        }
        CHARRANGE caret{};
        SendMessageW(edit, EM_EXGETSEL, 0, reinterpret_cast<LPARAM>(&caret));
        const auto next = std::lower_bound(searchMatches.begin(), searchMatches.end(), caret.cpMin,
            [](const CHARRANGE& range, LONG offset) { return range.cpMin < offset; });
        selectedMatch = next == searchMatches.end() ? 0 : static_cast<size_t>(next - searchMatches.begin());
        ShowMatch(highlight);
    }

    void MoveSearch(bool previous) {
        if (searchMatches.empty()) return;
        const auto count = searchMatches.size();
        selectedMatch = previous ? (selectedMatch + count - 1) % count : (selectedMatch + 1) % count;
        ShowMatch();
    }

    void ShowMatch(bool highlight = true) const {
        const bool found = !searchMatches.empty();
        EnableWindow(searchNext, found);
        EnableWindow(searchPrevious, found);
        EnableWindow(replaceCurrent, found);
        if (!found) {
            SetWindowTextW(searchCount, GetWindowTextLengthW(searchBox) ? L"0 / 0" : L"");
            return;
        }
        const auto count = std::to_wstring(selectedMatch + 1) + L" / " + std::to_wstring(searchMatches.size());
        SetWindowTextW(searchCount, count.c_str());
        if (!highlight) return;
        SendMessageW(edit, EM_EXSETSEL, 0, reinterpret_cast<LPARAM>(&searchMatches[selectedMatch]));
        SendMessageW(edit, EM_SCROLLCARET, 0, 0);
    }

    void ReplaceMatch() {
        if (!replaceOpen || searchMatches.empty()) return;
        wchar_t value[256]{};
        GetWindowTextW(replaceBox, value, static_cast<int>(std::size(value)));
        const auto current = searchMatches[selectedMatch];
        SendMessageW(edit, EM_EXSETSEL, 0, reinterpret_cast<LPARAM>(&current));
        SendMessageW(edit, EM_STOPGROUPTYPING, 0, 0);
        SendMessageW(edit, EM_REPLACESEL, TRUE, reinterpret_cast<LPARAM>(value));
        SendMessageW(edit, EM_STOPGROUPTYPING, 0, 0);
        RefreshSearch();
    }

    void CountWords() const {
        const auto source = EditorText();
        size_t words = 0;
        bool inWord = false;
        for (const auto ch : source) {
            WORD kind{};
            GetStringTypeW(CT_CTYPE1, &ch, 1, &kind);
            const bool word = (kind & (C1_ALPHA | C1_DIGIT)) != 0;
            if (word && !inWord) ++words;
            inWord = word;
        }
        const auto status = std::to_wstring(words) + (words == 1 ? L" palabra" : L" palabras");
        SetStatus(status.c_str());
    }

    void Invoke(WORD id) {
        if (id >= Home && id <= View) {
            SelectTab(static_cast<size_t>(id - Home));
            return;
        }
        const auto groups = Tabs[activeTab].groups;
        if (id >= GroupButton && id < GroupButton + groups.size()) {
            ChooseGroup(static_cast<size_t>(id - GroupButton));
            return;
        }
        const auto action = ActionIndex(id);
        if (action < buttons.size()) {
            const auto& entry = Actions[action];
            if (!entry.options.empty()) {
                PopupRows rows;
                const auto menu = MakeCommandMenu(entry.options, rows, entry.label);
                if (menu) {
                    const auto command = Choose(menu, buttons[action]);
                    if (command) Invoke(command);
                }
                return;
            }
            if (!Enabled(entry)) return;
        }
        if ((id >= SymbolCopyright && id <= SymbolInfinity) || (id >= SymbolBeta && id <= SymbolRegistered)) {
            const auto symbol = std::ranges::find(Symbols, id, &MenuItem::command);
            if (symbol != std::end(Symbols)) {
                const wchar_t value[] = {symbol->symbol, 0};
                InsertText(value);
            }
            return;
        }
        switch (id) {
        case RenameDocument: if (renameOpen) CloseRename(true); else OpenRename(); return;
        case RenameApply: if (renameOpen) ApplyRename(); return;
        case RenameCancel: if (renameOpen) CloseRename(true); return;
        case Save: PersistProject(SaveMode::Manual); return;
        case Settings: {
            const MenuItem options[] = {{L"Ajustar p\u00e1gina", FitPage}, {L"Ajustar ancho", FitWidth},
                {collapsed ? L"Expandir cinta" : L"Contraer cinta", Fold}};
            PopupRows rows;
            const auto menu = MakeCommandMenu(options, rows, L"Configuraci\u00f3n");
            if (!menu) return;
            const auto command = Choose(menu, settingsButton);
            if (command) Invoke(command);
            return;
        }
        case Autosave:
            autosave = !autosave;
            SetWindowTextW(autosaveButton, autosave ? L"Autoguardado activado" : L"Autoguardado desactivado");
            if (autosave) {
                if (projectPath.empty()) SetStatus(L"Guarda el proyecto para empezar a autoguardar.");
                else {
                    ScheduleAutosave();
                    SetStatus(L"Autoguardado activado.");
                }
            } else {
                KillTimer(window, SaveTimer);
                SetStatus(L"Autoguardado desactivado.");
            }
            return;
        case MoreTabs: ChooseTab(); return;
        case MoreGroups: ChooseOverflowGroup(); return;
        case Fold:
            collapsed = !collapsed;
            temporary = false;
            SetWindowTextW(foldButton, collapsed ? L"Expandir cinta" : L"Contraer cinta");
            Layout();
            return;
        case Cut:
        case Copy:
        case Paste:
        case Undo:
        case Redo: {
            const UINT command = id == Cut ? WM_CUT : id == Copy ? WM_COPY : id == Paste ? WM_PASTE :
                                 id == Undo ? EM_UNDO : EM_REDO;
            SendMessageW(edit, command, 0, 0);
            UpdateAvailability();
            SetFocus(edit);
            return;
        }
        case SelectAll:
            SendMessageW(edit, EM_SETSEL, 0, -1);
            SetFocus(edit);
            return;
        case Find: OpenSearch(); return;
        case Replace: OpenSearch(true); return;
        case ReplaceCurrent: ReplaceMatch(); return;
        case SearchNext: MoveSearch(false); return;
        case SearchPrevious: MoveSearch(true); return;
        case SearchClose: CloseSearch(); return;
        case Paragraph: InsertText(L"\r\n"); return;
        case DateShort:
        case DateLong:
        case DateIso:
        case TimeLocal: {
            const auto value = DateOrTimeValue(id);
            if (!value.empty()) InsertText(value.c_str());
            return;
        }
        case WordCount: CountWords(); return;
        case FitPage:
        case FitWidth:
            fitWidth = id == FitWidth;
            manualZoom = 0;
            scrollX = scrollY = 0;
            LayoutPage();
            return;
        case ZoomOptions: {
            PopupRows rows;
            const auto menu = MakeCommandMenu(ZoomChoices, rows, L"Zoom");
            if (!menu) return;
            const auto command = Choose(menu, zoomOptions, true);
            if (command) Invoke(command);
            return;
        }
        case ZoomActual: SetZoom(100); return;
        case ZoomOut: SetZoom(ZoomPercent() - ZoomStep); return;
        case ZoomIn: SetZoom(ZoomPercent() + ZoomStep); return;
        case Export:
            if (Publish()) SavePdf();
            return;
        }
    }
    void ScheduleAutosave() {
        projectDirty = true;
        if (autosave && !projectPath.empty()) SetTimer(window, SaveTimer, 1200, nullptr);
    }

    bool PersistProject(SaveMode mode) {
        auto path = projectPath;
        if (path.empty() || mode == SaveMode::SaveAs) {
            if (mode == SaveMode::Autosave) return false;
            wchar_t file[4096] = L"Documento.tsync";
            if (!path.empty()) wcsncpy_s(file, path.c_str(), _TRUNCATE);
            OPENFILENAMEW dialog{};
            dialog.lStructSize = sizeof(dialog);
            dialog.hwndOwner = window;
            dialog.lpstrFilter = L"Proyecto TeXSync (*.tsync)\0*.tsync\0";
            dialog.lpstrFile = file;
            dialog.nMaxFile = static_cast<DWORD>(std::size(file));
            dialog.lpstrDefExt = L"tsync";
            dialog.Flags = OFN_NOCHANGEDIR | OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST;
            if (!GetSaveFileNameW(&dialog)) return false;
            path = file;
        }
        if (!Publish() || !api.saveProject(path.c_str(), documentTitle.c_str())) {
            SetStatus(L"No se pudo guardar el proyecto.");
            return false;
        }
        projectPath = path;
        projectDirty = false;
        SetStatus(mode == SaveMode::Autosave ? L"Proyecto autoguardado." : L"Proyecto guardado.");
        return true;
    }

    void SavePdf() const {
        wchar_t path[4096] = L"TeXSync.pdf";
        OPENFILENAMEW dialog{};
        dialog.lStructSize = sizeof(dialog);
        dialog.hwndOwner = window;
        dialog.lpstrFilter = L"Documento PDF (*.pdf)\0*.pdf\0";
        dialog.lpstrFile = path;
        dialog.nMaxFile = static_cast<DWORD>(std::size(path));
        dialog.lpstrDefExt = L"pdf";
        dialog.Flags = OFN_NOCHANGEDIR | OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST;
        if (GetSaveFileNameW(&dialog)) {
            SetStatus(api.exportPdf(path) ? L"PDF exportado." : L"No se pudo exportar el PDF.");
        }
    }

    void SetStatus(const wchar_t* text) const { SetWindowTextW(statusBar, text); }
};
}

extern "C" __declspec(dllexport) int __cdecl texsync_run_preview(const NativeApi* api, int smoke) {
    if (!api) return 1;
    try {
        return Preview(*api).Run(smoke != 0);
    } catch (...) {
        return 6;
    }
}
