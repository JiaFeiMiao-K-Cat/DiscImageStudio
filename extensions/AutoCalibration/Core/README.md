# 自动标定（实验性）· C# 版

Disc Image Studio 1.8.0 的独立实验构建。侧边栏的自动标定页可制作或复用标定盘，测量后可保存盘片预设，并用该预设新建设计。

## 测量流程

1. 检查光驱和盘片状态。已有标定盘可直接测量。制作新标定盘前先检查可写容量，由 Disc Image Studio 的刻录接口流式写入 ISO，再确认卷标、镜像长度和抽检扇区。
2. Windows 优先使用 SPTI 发送 MMC 命令。打开 SPTI 设备或执行设备探测失败时改用 IMAPI2。对同一扇区比较普通读取、FUA 和零长度 FUA 刷新后的耗时，必要时使用远距离寻道减少缓存干扰。
3. 在内、中、外三个区域估计转动周期。盘片需要在三个区域都保持稳定的恒定角速度。连续 FUA 读取和 Windows 计时器谐波检查用于排除假周期。读速无法通过检查时尝试下一档。
4. 从中圈向两端逐步展开扇区间相位，优先测量能缩小全盘累计相位不确定度的扇区，并定期填补跨度较大的空白区。相位和预测偏差过大时插入更近的测点。比较恒螺距与带径向螺距变化的模型，并保留三个独立测点用于验证。结果显示拟合残差、独立复测误差和实际测量半径范围。

DVD 测量使用 ECC 块末端。CD 数据盘测量计入 CIRC 延迟，输出初始几何参数，沿轨绝对角度仍需拍照精调。当前支持单层 DVD 和 CD-R 标定盘，光驱固件和转接桥会影响可用读速及缓存策略。

## 代码位置

本项目只依赖上游的 DiscImageStudio.Core。Windows 光驱会话位于扩展目录的 Host/Burning。盘片识别、刻录前检查和 UI 集成位于 Host/App。

在仓库根目录使用 Windows 和 .NET 10 SDK 运行模拟测试与打包。

    dotnet run --project extensions/AutoCalibration/Tests/DiscImageStudio.AutoCalibrationTests.csproj -c Release
    .\extensions\AutoCalibration\Build.ps1

模拟覆盖 FUA、零长度 FUA 刷新、远距离寻道、DVD/CD、CLV 与宿主计时器拒判、取消和镜像校验。读速、转接桥、刻录成功率和最终图案精度仍需实物验证。

测量流程参考 [disc-probe](https://github.com/Ashley-QwQ/disc-probe)，并保留 [Discratcher](https://github.com/POPCORNBOOM/Discratcher) 标定镜像格式兼容性。授权和来源见本目录的 LICENSE、NOTICE 和项目根目录的第三方声明。
