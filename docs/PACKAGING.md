# 商店版与侧载版打包

两个打包入口使用独立的 UWP 项目、清单、证书配置、输出目录和 Visual Studio 用户设置：

| | 商店版 | 侧载版 |
| --- | --- | --- |
| 解决方案 | `Bangumi.sln` | `Bangumi.Sideload.sln` |
| 项目 | `Bangumi/Bangumi.csproj` | `Bangumi.Sideload/Bangumi.Sideload.csproj` |
| Manifest | `Bangumi/Package.appxmanifest` | `Bangumi.Sideload/Package.appxmanifest` |
| Identity Name | `CanghaiDragon.UWP` | `CanghaiDragon.UWP` |
| Identity Publisher | `CN=3BBB07F5-01F9-4CAF-B0A8-4C7B44B1348B` | `CN=dufu2` |
| PublisherDisplayName | `CanghaiDragon` | `CanghaiDragon` |
| PhoneProductId | `fca565a4-fdf4-42cb-9878-ed55dd598d56` | `dbc2bccd-638b-48f0-a662-b1f9b2b384f1` |
| 打包模式 | `StoreOnly` | `SideloadOnly` |
| 本地签名 | 默认不使用侧载证书 | `Bangumi.Sideload/Certificates/Bangumi_TemporaryKey.pfx` |
| 输出 | `Bangumi/AppPackages/` | `Bangumi.Sideload/AppPackages/` |

商店的 `Publisher` 是 Partner Center 分配的证书主体，不能用 `CN=CanghaiDragon` 替代；`CanghaiDragon` 是发布者显示名。商店关联文件保留在 `Bangumi/Package.StoreAssociation.xml`，侧载项目不包含商店关联。该关联文件和 PFX 均被 Git 忽略；请自行安全备份，不要提交私钥。侧载证书是原 `Bangumi/AppPackages/Bangumi_TemporaryKey.pfx` 的独立副本。

两项目通过 `Bangumi/Bangumi.Shared.items` 共用 C#、XAML 和资源项。新增或移除共用源码、页面、资源时，请更新该文件；两项目的依赖项和架构设置也应保持一致。两套 Manifest 分别维护；修改功能相关声明时应同步到两份，同时保留各自身份。

## 在 Visual Studio 中生成

不要通过同一个项目的配置下拉框在商店和侧载之间切换：创建应用包向导可以改写项目、Manifest、证书属性和关联文件，这些改动不一定受 Debug/Release 条件约束。请关闭当前解决方案后打开对应的解决方案，并对其中的 UWP 项目运行向导。

1. **商店版**：打开 `Bangumi.sln`，右键 `Bangumi` →“发布”→“创建应用包”，选择提交到 Microsoft Store 并使用已有商店应用。保持 `Package.StoreAssociation.xml` 中的 `CanghaiDragon.UWP` 关联，使用商店工作流，不要选择侧载证书。生成的 `.msixupload`/`.appxupload` 用于提交商店。项目默认 `StoreOnly` 和不使用本地签名；商店最终签名由商店处理。
2. **侧载版**：打开 `Bangumi.Sideload.sln`，右键 `Bangumi.Sideload` →“发布”→“创建应用包”，选择侧载，不关联商店。签名时选择该项目 `Certificates/Bangumi_TemporaryKey.pfx`，保留 `CN=dufu2`；按向导提示输入原证书密码或选择对应已安装证书。选择需要的 x86、x64、ARM64，输出位于侧载项目的 `AppPackages`。

向导仍能修改当前项目自己的文件；不要在商店项目运行侧载向导，也不要在侧载项目运行商店关联向导。每次打包后都要验证最终产物。`Bangumi.Packaging.targets` 会检查生成的主清单，以及检查时已经存在的上传清单的身份、显示名和 PhoneProductId；不匹配会中止打包。上传清单并非所有编译流程都会在检查时生成，所以最终归档仍须运行下方脚本检查。若商店关联缺失或侧载项目出现商店关联，也会中止。它不能保证向导没有修改当前项目。

## 检查最终安装包

在仓库根目录打开 PowerShell，分别对向导实际生成的文件运行（将路径替换成真实文件）：

```powershell
.\tools\Verify-PackageIdentity.ps1 -PackagePath 'Bangumi\AppPackages\实际文件.msixupload' -Flavor Store
.\tools\Verify-PackageIdentity.ps1 -PackagePath 'Bangumi.Sideload\AppPackages\实际目录\实际文件.msix' -Flavor Sideload
```

脚本只读取归档，递归检查上传包/捆绑包内的 `AppxManifest.xml`，输出身份、显示名、PhoneProductId 和签名文件是否存在；任何身份不符会报错。脚本不会验证签名有效性或证书信任：可使用 Windows SDK 的 `signtool verify /pa /v <侧载包路径>` 另行验证侧载包签名，设备还需要信任其签名证书。商店上传包的签名规则取决于商店工作流。

旧的 `Bangumi/AppPackages/Bangumi_1.0.0.0_x64.msixupload` 已经包含 `CN=dufu2`，不是正确的商店上传包；不要提交它。需要生成新商店包并运行上述检查。
