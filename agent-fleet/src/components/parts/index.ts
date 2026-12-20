/*
  The parts a layout is made of. A layout imports them from here and only places them: no part loads anything that a
  second copy would load again (the page's DataSources does that), and a panel's button can be put anywhere (the
  panel itself is mounted by the page). Most take `className` for their place in the layout.
*/

export { ChatSlot } from "../chat/chatHost";
export { ChatFill, type OutletName } from "../chat/outlets";

export { SessionsList } from "../chatPage/SessionPanel";
export { NewChatButton } from "../chatPage/NewChatButton";
export { ChatTitle } from "../chatPage/ChatTitle";
export { ProjectFolderBar as ProjectFolder } from "../chatPage/ProjectFolderBar";
export { SetupBanner } from "../setup/SetupBanner";

export { NeedsYou } from "../inbox/NeedsYou";
export { RunningPlans } from "../inbox/RunningPlans";
export { SinceYouLooked } from "../inbox/SinceYouLooked";

export { MachinesList } from "../chatPage/MachinesList";
export { MachinesButton } from "../chatPage/MachinesButton";
export { RecentActivity } from "../chatPage/RecentActivity";
export { HubModeToggle, PlanModeToggle } from "../chatPage/FleetToggles";
export { MachinesModelsButton, openMachines } from "../machines/MachinesSheet";

export { PlansButton } from "../plan/PlansButton";
export { NotificationBell } from "../plan/NotificationBell";
export { LiveViewLink } from "../plan/LiveViewLink";
export { ModelLabLink } from "../model-lab/ModelLabLink";
export { ContextButton } from "../contextPanel/ContextPanel";
export { ConfigButton } from "../config/ConfigPanel";
export { HelpButton } from "../chatPage/HelpPanel";
export { LogsButton } from "../chatPage/LogPanel";
export { ThemeSwitch } from "../theme/ThemeSwitch";
export { openConfig } from "../setup/setupApi";
export { openPanel } from "../panels/panelStore";

// What the parts show and do, for a layout that offers the same in its own way (a command menu, a count).
export { useSessions } from "../chatPage/sessionStore";
export { useFleetStatus } from "../chatPage/fleetStatusStore";
export { useHubMode, usePlanMode } from "../chatPage/fleetToggleStore";
export { usePlanInbox, waitingPlanCount } from "../plan/planInboxStore";
export { useWaitingApprovals } from "../approvals/approvalStore";
export { useThemeChoice } from "../theme/useTheme";
export { useLayoutChoice } from "../layout/useLayout";
