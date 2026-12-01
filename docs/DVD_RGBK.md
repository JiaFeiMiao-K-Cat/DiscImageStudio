# DVD 彩色绘图（实验）

选择威宝 43533 / 43523、铼德 E 时代 DVD-R 或威宝 43284 / 43285 DVD-RW 的完整实测预设，在「导出」或「刻录」页启用「彩色绘图（实验）」。设置随工程保存。无随盘文件时导出纯绘图镜像。添加文件时，ISO 文件系统和绘图分占不同的扇区，绘图区按 16 扇区 ECC 块对齐并使用原盘面坐标。`.iso.json` 记录 RGBK 类型和绘图范围。

在「预览」页选择「设计投影」，可从工程合成图查看模型预测的 RGBK 色彩。选择带 RGBK 标记的 `.iso` 时，界面会提示切换到「设计投影」。灰度镜像可继续用「成品读回」预览。

刻录 DVD-R 时需要与预设类型、容量匹配的空白单层盘。DVD-RW 则核对介质 ID `MCC 01RW4X`，已有数据时按正常流程要求确认快速擦除。43284 的整盘流式刻录已通过分布于首尾和盘面中间的 22 个 ECC 块数据回读。DVD-R 的光谱比较使用 `0x00` 扇区头，DVD-RW 使用 `0x20`，均重算 IED、EDC 和 PI/PO。可见色彩和对比度需在指定灯位下实测。

## 图案的分配

程序把合成图转换为四种纹理的面积比例。色彩超出候选原色的范围时，按相同亮度降低饱和度。沿螺旋轨道按帧中心采样图案，再用轨道和方位决定每个区段选用的 R、G、B 或 K。一个 ECC 块含 384 个可分配颜色的数据帧，每帧沿轨约 0.198 mm。DVD 光驱按完整 ECC 块生成校验字节并完成同步和 EFMPlus 调制。配比计算和帧分配沿用 RayInk 的方法。[RayInk 色彩合成](https://github.com/r-value/RayInk/blob/4b51e091e24f20321781233b7a92e7ffcdd2afaf/docs/how-it-works.md#5-color-synthesis--gamut)

## 观察和测量

1. 数据面朝相机。镜头沿盘面法线对准待测区域，把小白光源从法线偏移约 **23.6°**，其盘面投影沿待测区的轨道切线。灯高 30 cm 时，可从测点正上方横移约 13.1 cm。固定灯和相机，转动盘片，让想测的区域依次进入亮区。
2. 固定曝光、白平衡和焦点，使用 RAW 并避开过曝或镜面亮斑。对比度取近似同半径、同灯位的 W 和 K 区域在线性图像中的亮度比 `Y_W / Y_K`。可以把 W 和 K 先后旋转到同一测点，再取远离图案边缘的区域。另拍一张同曝光的关灯帧可估计环境背景。若 K 接近噪声底，报告对比度下限。
3. 测色时固定入射角、灯的光谱及拍摄设置。用标定相机估算 CIE XYZ，或用光谱仪读出射光谱并积分。原图足以测局部呈色和亮暗差。完整色域需要在同一介质上用单独的 RGBK 纯色参考测量。[RayInk RAW 色彩标定](https://github.com/r-value/RayInk/blob/4b51e091e24f20321781233b7a92e7ffcdd2afaf/docs/color-calibration.md#step-2-photograph-in-raw-linear-prophoto-rgb)

## 开发验证

可以用已实刻工程的 8192×8192 合成 PNG 和原始彩色供流测量报告，核对 DIS 生成的整盘载荷 SHA-256 及 22 个抽样 ECC 块。该验证把数据送入哈希流，磁盘只需放输入图和测量记录。

```powershell
dotnet run --project tests/DiscImageStudio.ArchitectureTests --configuration Release -- --test-dvd-rgbk-artwork <composite.png> <artwork-measured.json>
```
