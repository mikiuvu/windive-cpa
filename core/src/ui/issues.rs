use serde_json::{json, Value};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Action {
    Retry,
    SwitchModelAndRetry,
    SignIn,
    AccessibilitySettings,
    ScreenSettings,
    CheckScreenRecording,
    AllowMicrophone,
    MicrophoneSettings,
    EngineSettings,
    Edit,
}

impl Action {
    pub fn name(self) -> &'static str {
        match self {
            Action::Retry => "retry",
            Action::SwitchModelAndRetry => "switchModelAndRetry",
            Action::SignIn => "signIn",
            Action::AccessibilitySettings => "accessibilitySettings",
            Action::ScreenSettings => "screenSettings",
            Action::CheckScreenRecording => "checkScreenRecording",
            Action::AllowMicrophone => "allowMicrophone",
            Action::MicrophoneSettings => "microphoneSettings",
            Action::EngineSettings => "engineSettings",
            Action::Edit => "edit",
        }
    }

    pub fn title(self) -> &'static str {
        match self {
            Action::SignIn => if cfg!(feature="zh-cn") { "登录" } else { "Sign In" },
            Action::AllowMicrophone => if cfg!(feature="zh-cn") { "允许" } else { "Allow" },
            Action::MicrophoneSettings
            | Action::AccessibilitySettings
            | Action::ScreenSettings
            | Action::EngineSettings => if cfg!(feature="zh-cn") { "打开设置" } else { "Open Settings" },
            Action::CheckScreenRecording => if cfg!(feature="zh-cn") { "检查权限" } else { "Check Access" },
            Action::Retry => if cfg!(feature="zh-cn") { "重试" } else { "Retry" },
            Action::SwitchModelAndRetry => if cfg!(feature="zh-cn") { "尝试默认设置" } else { "Try Default" },
            Action::Edit => if cfg!(feature="zh-cn") { "编辑" } else { "Edit" },
        }
    }
}

#[derive(Clone, Debug, PartialEq)]
pub struct Button {
    pub name: &'static str,
    pub title: String,
}

#[derive(Clone, Debug, PartialEq)]
pub struct Content {
    pub title: String,
    pub detail: Option<String>,
    pub icon: &'static str,
    pub button: Option<Button>,
    pub link: Option<String>,
    pub approval: Option<String>,
    pub dismissible: bool,
    pub quiet: bool,
}

impl Content {
    pub fn message(title: &str) -> Content {
        Content {
            title: title.to_owned(),
            detail: None,
            icon: "exclamationmark.circle",
            button: None,
            link: None,
            approval: None,
            dismissible: true,
            quiet: false,
        }
    }

    pub fn json(&self) -> Value {
        json!({
            "title": self.title,
            "icon": self.icon,
            "action": self.button.as_ref().map(|button| button.name),
            "actionTitle": self.button.as_ref().map(|button| &button.title),
            "dismissible": self.dismissible,
        })
    }
}

pub struct Issue {
    pub name: &'static str,
    title: &'static str,
    icon: &'static str,
    action: Option<Action>,
    dismissible: bool,
}

const fn issue(
    name: &'static str,
    title: &'static str,
    icon: &'static str,
    action: Option<Action>,
    dismissible: bool,
) -> Issue {
    Issue { name, title, icon, action, dismissible }
}

use Action::*;

const LOCK: &str = "lock";
const PERSON: &str = "person.crop.circle";
const DRIVE: &str = "externaldrive";
const SERVER: &str = "server.rack";
const CLOUD: &str = "cloud";
const CAPTURE: &str = "rectangle.dashed.badge.record";
const NO_MIC: &str = "mic.slash";
const NO_SHIELD: &str = "shield.slash";

pub const ISSUES: &[Issue] = &[
    issue("modelBusy", if cfg!(feature="zh-cn") { "模型繁忙" } else { "Model is busy" }, CLOUD, Some(Retry), true),
    issue("modelBusyTryDefault", if cfg!(feature="zh-cn") { "模型繁忙" } else { "Model is busy" }, CLOUD, Some(SwitchModelAndRetry), true),
    issue("signIn", if cfg!(feature="zh-cn") { "请先登录 ChatGPT" } else { "Sign in to ChatGPT to continue" }, PERSON, Some(SignIn), false),
    issue("signingIn", if cfg!(feature="zh-cn") { "请在浏览器中完成登录" } else { "Finish signing in to ChatGPT in your browser" }, "globe", None, false),
    issue("accessDenied", if cfg!(feature="zh-cn") { "当前账号没有 Skydive 权限" } else { "This account doesn’t have Skydive access" }, LOCK, Some(Retry), false),
    issue("credentialsUnavailable", if cfg!(feature="zh-cn") { "无法读取 ChatGPT 账号" } else { "Couldn’t read your ChatGPT account" }, PERSON, Some(Retry), true),
    issue("accessUnavailable", if cfg!(feature="zh-cn") { "无法验证使用权限" } else { "Couldn’t verify your access" }, LOCK, Some(Retry), true),
    issue("accountChanged", if cfg!(feature="zh-cn") { "ChatGPT 账号已更改" } else { "Your ChatGPT account changed" }, PERSON, Some(Retry), true),
    issue("networkRequirements", if cfg!(feature="zh-cn") { "当前网络配置不支持 Skydive" } else { "Codex network requirements block Skydive" }, LOCK, Some(Retry), true),
    issue(
        "accessibility",
        if cfg!(feature="zh-cn") { "请开启辅助功能以控制 Mac" } else { "Allow Accessibility to control your Mac" },
        "accessibility",
        Some(AccessibilitySettings),
        false,
    ),
    issue("screenRecording", if cfg!(feature="zh-cn") { "请允许屏幕录制" } else { "Allow Screen Recording to see your screen" }, CAPTURE, Some(ScreenSettings), false),
    issue("screenCaptureDenied", if cfg!(feature="zh-cn") { "屏幕采集被阻止" } else { "Screen capture was blocked" }, CAPTURE, Some(CheckScreenRecording), false),
    issue("microphoneRequest", if cfg!(feature="zh-cn") { "请允许访问麦克风以使用语音" } else { "Allow microphone access to use voice" }, NO_MIC, Some(AllowMicrophone), true),
    issue("microphoneSettings", if cfg!(feature="zh-cn") { "麦克风权限已关闭" } else { "Microphone access is off" }, NO_MIC, Some(MicrophoneSettings), true),
    issue("inputMonitor", if cfg!(feature="zh-cn") { "无法检测键盘或鼠标输入" } else { "Couldn’t detect keyboard or mouse input" }, "keyboard", Some(Retry), true),
    issue("captureFailed", if cfg!(feature="zh-cn") { "无法采集屏幕" } else { "Couldn’t capture your screen" }, "display", Some(Retry), true),
    issue("captureScale", if cfg!(feature="zh-cn") { "请选择较小的采集尺寸" } else { "Choose a smaller capture size" }, "display", Some(EngineSettings), true),
    issue("captureScaleFixed", if cfg!(feature="zh-cn") { "采集尺寸过大" } else { "Capture size is too large" }, "display", None, true),
    issue("voiceFailed", if cfg!(feature="zh-cn") { "无法启动语音" } else { "Couldn’t start voice" }, NO_MIC, Some(Retry), true),
    issue("voiceStopFailed", if cfg!(feature="zh-cn") { "无法结束语音" } else { "Couldn’t finish stopping voice" }, NO_MIC, None, true),
    issue("modelUnavailable", if cfg!(feature="zh-cn") { "此 Skydive 模型暂不可用" } else { "This Skydive model is unavailable" }, CLOUD, Some(Retry), true),
    issue("serviceUnavailable", if cfg!(feature="zh-cn") { "Skydive 暂不可用" } else { "Skydive is unavailable" }, CLOUD, Some(Retry), true),
    issue("connectionFailed", if cfg!(feature="zh-cn") { "无法连接 Skydive" } else { "Couldn’t connect to Skydive" }, "wifi.exclamationmark", Some(Retry), true),
    issue("disconnected", if cfg!(feature="zh-cn") { "连接中断" } else { "Connection lost" }, "wifi.slash", Some(Retry), true),
    issue("conversationEnded", if cfg!(feature="zh-cn") { "会话已结束" } else { "The conversation ended" }, "bubble.left", None, true),
    issue("taskNotStarted", if cfg!(feature="zh-cn") { "无法启动任务" } else { "Couldn’t start the task" }, "exclamationmark.circle", Some(Retry), true),
    issue("taskSaveFailed", if cfg!(feature="zh-cn") { "无法保存请求" } else { "Couldn’t save your request" }, DRIVE, Some(Retry), true),
    issue("taskLoadFailed", if cfg!(feature="zh-cn") { "无法加载已保存的任务" } else { "Couldn’t load saved tasks" }, DRIVE, Some(Retry), true),
    issue(
        "taskStoreInUse",
        if cfg!(feature="zh-cn") { "另一会话正在使用本账号的任务，请关闭后重试。" } else { "Another Skydive session is using this account’s tasks. Close it and try again." },
        DRIVE,
        Some(Retry),
        true,
    ),
    issue("requestTooLong", if cfg!(feature="zh-cn") { "请缩短请求后再发送" } else { "Shorten your request to send it" }, "text.alignleft", Some(Edit), true),
    issue("historyUnavailable", if cfg!(feature="zh-cn") { "无法恢复会话" } else { "Couldn’t restore the conversation" }, "clock.arrow.circlepath", None, true),
    issue("approvalFailed", if cfg!(feature="zh-cn") { "无法发送批准结果" } else { "Couldn’t send approval" }, NO_SHIELD, None, true),
    issue("safetyBlocked", if cfg!(feature="zh-cn") { "自动审核已阻止此操作" } else { "Action blocked by auto-review" }, NO_SHIELD, None, true),
    issue("safetyStopped", if cfg!(feature="zh-cn") { "出于安全考虑，任务已停止" } else { "Task stopped for safety" }, NO_SHIELD, None, true),
    issue("safetyCheck", if cfg!(feature="zh-cn") { "正在检查操作安全性…" } else { "Checking this action for safety…" }, "shield", None, false),
    issue("slowConnection", if cfg!(feature="zh-cn") { "网络连接较慢" } else { "Slow connection" }, "wifi.exclamationmark", None, true),
    issue("chooseEngine", if cfg!(feature="zh-cn") { "请选择引擎" } else { "Choose an engine to continue" }, SERVER, Some(EngineSettings), false),
    issue("remoteEngineUnavailable", if cfg!(feature="zh-cn") { "请选择本机连接" } else { "Choose This Mac to connect" }, SERVER, Some(EngineSettings), true),
    issue("invalidConnection", if cfg!(feature="zh-cn") { "请检查引擎连接" } else { "Check your engine connection" }, SERVER, Some(EngineSettings), true),
    issue("runtimeSettings", if cfg!(feature="zh-cn") { "请检查引擎设置" } else { "Check your engine settings" }, "gearshape", Some(EngineSettings), true),
    issue("transceiverCredentials", if cfg!(feature="zh-cn") { "无法验证连接，请检查域名与密钥" } else { "Couldn’t verify the connection" }, "key", Some(Retry), true),
    issue("credentialsNotRenewed", if cfg!(feature="zh-cn") { "无法更新 ChatGPT 登录凭据" } else { "Couldn’t renew your ChatGPT credentials" }, "key", Some(Retry), true),
];

pub fn title(name: &str) -> Option<&'static str> {
    ISSUES.iter().find(|issue| issue.name == name).map(|issue| issue.title)
}

pub fn content(name: &str) -> Option<Content> {
    ISSUES.iter().find(|issue| issue.name == name).map(|issue| Content {
        icon: issue.icon,
        button: issue.action.map(|action| Button { name: action.name(), title: action.title().to_owned() }),
        dismissible: issue.dismissible,
        quiet: matches!(issue.name, "voiceStopFailed" | "slowConnection"),
        ..Content::message(issue.title)
    })
}
