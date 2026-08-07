# oss-quick-upload

> 在 Windows 上右键选中文件即可上传到阿里云 OSS，拿到一条 7 天有效的下载命令，
> 让内网服务器直接 `wget` 拉取 —— 绕开服务器公网出流量费。

一个约 60MB 的单文件 Windows 桌面程序，零依赖，不需要安装运行时。

![主界面](docs/screenshot-main.png)

---

## 解决什么问题

如果你有一台内网服务器，通过 frp 之类的工具借助云服务器暴露到公网，那么每次往它拷大文件，
数据都要**穿过云服务器两次**，按量计费的公网带宽既慢又贵。

```
传统做法：  本机 ──> 云服务器(frp) ──> 内网服务器      云服务器出流量收费，带宽还小

本工具：    本机 ──> 阿里云 OSS                      上传方向免费
                        │
            内网服务器 <┘  wget 直连                 OSS 出流量单价更低、带宽更大
```

两个关键收益：

1. **上传方向完全免费** —— OSS 不对公网入流量收费；
2. **省掉一次中转** —— OSS 直发目标服务器，路径更短。

成本上大约能省三分之一，但**真正的收益是速度**：按量计费的云服务器带宽通常只有几十 Mbps，
而 OSS 能跑满目标服务器的下行带宽，大文件传输经常是从小时级降到分钟级。

> 具体费率以阿里云官网当前价目为准。流量稳定的话建议购买 OSS 下行流量资源包。

---

## 功能

- **右键菜单上传** —— 任意文件上右键即可上传，软件不必处于运行状态
- **断点续传** —— 自动分片，网络中断后可续传；分片大小随文件自动调整，无实际大小上限
- **自动生成下载命令** —— 上传完成后自动生成 `wget` 命令并复制到剪贴板，可选附带 MD5 校验
- **上传队列** —— 多选文件、或上传过程中继续追加文件，都会汇入同一个队列
- **历史记录** —— 查看历史上传、随时重新生成下载链接、手动删除云端文件
- **设备隔离** —— 每台电脑在 OSS 上有独立目录，互不干扰
- **凭证加密** —— AccessKeySecret 经 Windows DPAPI 加密存储，界面不显示明文
- **自动清理** —— 配合 OSS 生命周期规则，文件到期自动删除，不占存储

---

## 快速开始

### 第一步：阿里云侧准备

**1. 创建 Bucket**

建议新建一个专用 Bucket，读写权限设为**私有**，关闭公共读和静态网站托管。

**2. 创建 RAM 子账户**

不要使用主账号 AccessKey。在 RAM 控制台创建子账户，只授予以下权限：

```json
{
  "Version": "1",
  "Statement": [
    {
      "Effect": "Allow",
      "Action": [
        "oss:PutObject",
        "oss:GetObject",
        "oss:DeleteObject",
        "oss:AbortMultipartUpload",
        "oss:ListParts"
      ],
      "Resource": ["acs:oss:*:*:<你的Bucket名>/upload/*"]
    },
    {
      "Effect": "Allow",
      "Action": ["oss:ListObjects"],
      "Resource": ["acs:oss:*:*:<你的Bucket名>"],
      "Condition": { "StringLike": { "oss:Prefix": ["upload/*"] } }
    }
  ]
}
```

权限被限制在 `upload/` 前缀内，即使密钥泄露也碰不到 Bucket 里的其他数据。

**3. 配置生命周期规则**

控制台 → 进入 Bucket → 【数据管理】→【生命周期】→ 创建规则：

| 字段 | 值 |
| --- | --- |
| 策略 | 按前缀匹配（**不要**选整个 Bucket） |
| 前缀 | `upload/` |
| 文件过期策略 | 距最后修改时间 **8 天**后删除 |
| 碎片过期策略 | 距碎片创建 **1 天**后删除 |

两个注意点：

- **为什么是 8 天而不是 7 天**：生命周期是后台每天扫描、非精确删除，可能延迟数小时。
  下载链接有效期 7 天，留 1 天缓冲，避免出现"链接还没过期文件已经没了"。
- **碎片清理不能省**：分片上传失败会留下已传分片，它们**在文件列表里看不见但持续计费**。

### 第二步：安装与配置

1. 下载 `OssQuickUpload.exe`（或按下方说明自行构建），放在一个固定目录
2. 双击运行 → 【设置】→ 填写 Endpoint / Bucket / AccessKeyId / AccessKeySecret
3. 点【测试连接】确认配置无误
4. 点【开启右键上传】完成注册表注册

Endpoint 填形如 `oss-cn-chengdu.aliyuncs.com` 的地址，**不是** Bucket 域名。
填写时界面会实时显示识别到的区域。

<img src="docs/screenshot-settings.png" alt="设置界面" width="470">

AccessKeySecret 保存后不再显示明文，留空表示保持不变。

### 第三步：使用

1. 在任意文件上右键 → 【闪传到 OSS】（菜单文案可在设置中自定义）
2. 上传完成后命令已复制到剪贴板
3. 到目标服务器上粘贴执行：

```bash
wget -O "文件名.tar.gz" "https://..." && md5sum "文件名.tar.gz"
```

> URL 一定要带双引号 —— 签名里含 `&`，不加引号会被 shell 截断。生成的命令已经处理好了。

---

## 从源码构建

只需要 **.NET SDK 10**，不需要 Visual Studio。

```powershell
git clone https://github.com/nysheng/oss-quick-upload.git
cd oss-quick-upload

# 一键安装开发环境（管理员 PowerShell）
.\scripts\install-dev-env.ps1

# 开发构建
.\scripts\build.ps1
.\scripts\build.ps1 -Run          # 构建并启动

# 产出可分发的单文件 exe -> dist\
.\scripts\publish.ps1
```

三个脚本都不依赖 `dotnet` 是否在 PATH 中，刚装完 SDK 没重开终端也能直接跑。

产物是「单文件 + 自包含 + 压缩」的 exe，约 60MB，目标机器**无需安装 .NET 运行时**。

---

## 安全说明

- **密钥存储**：AccessKeySecret 经 Windows DPAPI 加密，绑定当前 Windows 用户账户。
  配置文件被拷到另一台电脑或另一个 Windows 用户下**无法解密**。
- **但要清楚边界**：只要密钥存在客户端，理论上就能被本机拥有同等权限的攻击者提取。
  DPAPI 防的是"配置文件泄露"，**真正的防线是 RAM 最小权限**（见上文策略）。
- **下载链接**：预签名 URL 不包含 AccessKeySecret，泄露不会导致密钥泄露，
  但在有效期内任何人都能下载该文件。**敏感文件请自行加密后再上传。**
- 本工具**不内置任何 OSS 配置**，所有连接信息默认为空，由使用者自行填写。

---

## 已知限制

| 限制 | 说明 |
| --- | --- |
| Windows 11 右键菜单被折叠 | 菜单项位于【显示更多选项】中，这是系统行为。要显示在一级菜单需 Sparse MSIX + 代码签名 |
| 首次运行有 SmartScreen 拦截 | 未做代码签名，点【更多信息】→【仍要运行】即可 |
| 链接有效期最长 7 天 | OSS V4 签名的硬上限。过期后可在历史记录里重新生成 |
| 不支持文件夹 | 目前只处理单个文件，可自行打包成压缩包后上传 |
| 仅支持 Windows | 依赖 WPF、注册表和 DPAPI |

---

## 项目结构

```
src/OssQuickUpload/
├── App.xaml.cs            入口与模式分发（主界面 / --upload / 注册菜单）
├── Core/
│   ├── Config/            配置与 DPAPI 凭证加密
│   ├── Device/            设备标识（决定 OSS 上的独立目录）
│   ├── Oss/               OSS 交互：V4 签名、断点续传、预签名 URL、对账
│   ├── Upload/            上传任务队列
│   ├── Ipc/               单实例协调（Mutex + 命名管道）
│   ├── History/           SQLite 历史记录
│   └── Shell/             右键菜单注册表操作
└── Views/                 三个窗口 + 主题样式
```

设计细节、取舍理由和踩过的坑记录在 [文件上传设计方案.md](文件上传设计方案.md)。

---

## 第三方依赖

| 依赖 | 用途 | 许可证 |
| --- | --- | --- |
| Aliyun.OSS.SDK.NetCore | 阿里云 OSS 官方 SDK | Apache-2.0（以上游仓库声明为准） |
| Microsoft.Data.Sqlite | 本地历史记录 | MIT |
| SQLitePCLRaw | SQLite 原生库 | Apache-2.0 |

---

## 许可证

[MIT](LICENSE) © 2026 nysheng

## 联系

- 作者：nysheng
- 邮箱：mail2nys [at] 163.com
- 问题反馈请优先使用 Issues
