# 背景工坊 · BazaarBackdrop 0.1.7

为《The Bazaar》主菜单和英雄选择大厅设置本地背景。适用于 Windows 版游戏和 BepInEx 5，可与 BazaarPlusPlus 一起使用。

## 安装与使用

1. 退出游戏。将压缩包里的 BepInEx 文件夹解压到游戏根目录，或把 BazaarBackdrop.dll 放入 BepInEx/plugins/BazaarBackdrop/。

   完整安装包包含「月河夜影」「罗德岛光影」「星尘秘境」三款动态背景。仅安装 DLL 时可从在线图库下载素材或自行添加。

   ```text
   BepInEx/
   ├─ plugins/BazaarBackdrop/
   │  ├─ BazaarBackdrop.dll
   │  └─ Backgrounds/          预设与自定义素材
   └─ config/BazaarBackdrop.json  保存设置时生成
   ```

2. 把 PNG、JPG、JPEG、WebP 图片或 H.264 编码的 MP4 视频直接放入 BepInEx/plugins/BazaarBackdrop/Backgrounds/。首次启动会自动创建此目录，子文件夹不会被扫描。
3. 进入大厅，点击「背景工坊」金色笔尖按钮。未安装 BazaarPlusPlus 时，按钮位于右上方。点击「打开目录」可添加素材，返回后点击「刷新」。
4. 点击卡片即可应用并保存。可调整画面压暗程度，选择「铺满裁剪」或「完整适应」。呼吸和视差仅用于铺满裁剪的静态图片。视频静音循环播放。
5. 点击「预览」可隐藏居中面板，查看完整大厅背景。点击底部「返回背景工坊」可回到原来的浏览位置。点击「关闭」或面板外部即可退出，预览时也可按 Esc 退出工坊。

点击「恢复原版」可切回游戏背景。WebP 需要 Windows 的 WebP 图像扩展。素材无法解码时会显示游戏原背景，详情见 BepInEx 日志。进入对局会停止播放并释放背景和缩略图资源。

视频预览会缓存在 Windows 临时目录的 `BazaarBackdrop-thumbs` 文件夹中。清除缓存后，下次打开工坊时会重新生成预览。

## 在线图库

切换到「在线图库」即可浏览背景。「刷新」会重新获取图库。点击卡片流式下载到 `Backgrounds/`，卡片显示实时进度，再次点击可取消。下载完成后会校验大小和 SHA-256 并自动应用。已下载的背景可直接点击应用。关闭工坊或进入对局会取消下载。

默认从 GitHub 的 `catalog-v1` 发布页读取 `backdrop-catalog.json`。如需更换图库，请在退出游戏后编辑 `BepInEx/config/BazaarBackdrop.json`，将 `CatalogUrl` 设为可信的 HTTPS 清单地址（不含账号、查询参数或片段）。无效地址会恢复默认值。

## 性能诊断

切换到「性能诊断」可查看当前大厅的实时 FPS、平均 FPS、1% Low、最大帧耗时、卡顿帧（>33ms / >50ms）、源视频分辨率与自动降采样状态、插件背景与缩略图显存、进程内存，以及进入对局后的显存释放校验。

- 点击「悬浮监控：开/关」可在左上角显示轻量半透明监控条（不拦截点击、不干扰游戏按钮），方便在切换 4K 动态背景与「恢复原版」或进入对局时实时对比。
- 点击「重置采样」可清空采样窗口，用于干净的 A/B 对比。
- 点击「复制摘要」或「导出报告」可将无敏感路径的纯文本诊断报告复制到剪贴板，或保存到 `BepInEx/plugins/BazaarBackdrop/BazaarBackdrop-perf-*.txt`。

## Windows 在线更新

在工坊顶部点击「检查更新」。发现新版后点击「更新 v…」立即下载。插件核对文件大小和 SHA-256，显示「已就绪」后可继续游戏。正常退出游戏后，Windows PowerShell 会自动替换插件 DLL，下次启动生效。无需启动器，Backgrounds/ 和配置保持不变。

关闭工坊会取消进行中的检查或下载。已就绪的更新不受影响。默认从 GitHub 最新发布获取更新，仅将配置中的 UpdateFeedUrl 指向可信的 HTTPS 来源。

## 卸载

退出游戏，备份想保留的素材，删除 BepInEx/plugins/BazaarBackdrop/ 文件夹。如需清除设置，再删除 BepInEx/config/BazaarBackdrop.json。
