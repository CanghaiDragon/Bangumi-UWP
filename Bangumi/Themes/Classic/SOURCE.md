# Classic template provenance

In Bangumi UWP the same dictionary is packaged as `Classic.txt` and loaded with `XamlReader` during Classic startup. The RCDATA loading description below refers to the original WinUI 2.8 template project.

`Classic.xaml` is derived from the design-time XAML shipped with Windows SDK **10.0.14393.0**:

- `D:\WindowsSDK\DesignTime\CommonConfiguration\Neutral\UAP\10.0.14393.0\Generic\generic.xaml` — implicit styles and control templates.
- `D:\WindowsSDK\DesignTime\CommonConfiguration\Neutral\UAP\10.0.14393.0\Generic\themeresources.xaml` — theme resources used by those templates.

SHA-256 of the installed source files:

- `generic.xaml`: `E87B829DEAC6BE25B00DF531C6731EE1FE2883B6ABBB9A0803CA5611516018E0`
- `themeresources.xaml`: `22164380349E9701D27CEFBAE2F4D32170448D349F888C28E5D010DAAC6AE298`

The extracted dictionary contains implicit styles for Button, TextBox, ComboBox, ComboBoxItem, CheckBox, RadioButton, Slider, ToggleSwitch, ProgressBar, ScrollBar, ScrollViewer, ToolTip, MenuFlyoutPresenter, MenuFlyoutSeparator, MenuFlyoutItem, ToggleMenuFlyoutItem, and MenuFlyoutSubItem, plus the keyed `AutoSuggestBoxTextBoxStyle` and implicit `AutoSuggestBox` style. The additional menu and AutoSuggestBox theme resources are copied into the corresponding `Default`, `Light`, and `HighContrast` dictionaries. The templates themselves have not been modernized or manually recreated.

Windows 10 14393 predates NavigationView. The `NavigationView*` resource aliases in `Classic.xaml` are small, local compatibility approximations based on the 14393 ListView selection brushes; they are not copied 14393 NavigationView templates.

The dictionary is embedded in the Win32 executable as an RCDATA resource and parsed only for Classic mode. This keeps the XAML dictionary separate and reusable while avoiding changes to the MSIX manifest or package project.

The source XAML carries Microsoft's copyright notice. The installed SDK license is `D:\WindowsSDK\Licenses\10.0.14393.0\sdk_license.rtf`. Preserve the attribution and review the applicable SDK license before distributing the extracted XAML separately or shipping it to third parties; this project does not grant a new license to Microsoft's template source.

## Compatibility notes

- No control template was intentionally changed to use newer visual conventions.
- Template and theme-resource markup is parsed by the current system XAML runtime at startup; the current 1903+ runtime has not been exercised against every extracted template in this change.
- A static comparison with the 10.0.26100.0 design templates found additional newer ComboBox overlay/editable states, ScrollBar collapsed/expanded states, ScrollViewer overlay-separator states, and a few newer named elements. The 14393 templates retain their original states and template parts; those newer visual states are intentionally not synthesized. Their exact effect on a given current OS build remains an on-device verification item.
- If the dictionary cannot be parsed at startup, the loader catches the XAML error and continues with the existing WinUI 2.8 Version1 square-corner resources instead of aborting application startup.
- The extracted 14393 MenuFlyout and AutoSuggestBox templates have not been exercised against the current XAML runtime. In particular, verify the outer flyout surface radius and AutoSuggestBox keyboard, clear/search-button, suggestion-selection, and dismissal behavior on device.
- In addition to the existing Classic-only zero corner-radius overrides, the only new non-template XAML resources are the Classic-only NavigationView aliases above.
- System palette keys such as `SystemAccentColor` and the `SystemColor*` high-contrast values remain supplied by the XAML runtime and Windows theme.
