import { PilotRoleName } from '../pilot-roles';
import { IconName } from './icon';

/** One destination in the side navigation and on the role dashboard. */
export interface NavItem {
  readonly label: string;
  readonly route: string;
  /** One plain sentence shown on the dashboard tile. */
  readonly description: string;
  /** Link text on the dashboard when it should differ from the navigation label. */
  readonly dashboardLabel?: string;
  readonly icon: IconName;
}

export interface NavGroup {
  readonly label: string;
  readonly items: readonly NavItem[];
}

const menteeProfile: NavItem = { icon: 'user', label: 'Mentee profile', route: '/mentee-profile', description: 'Upload your resume, approve your skills and request a mentor.' };
const mentorProfile: NavItem = { icon: 'user', label: 'Mentor profile', dashboardLabel: 'Edit mentor profile', route: '/mentor-profile', description: 'Keep your background, skills and mentee capacity current.' };
const meetings: NavItem = { icon: 'calendar-check', label: 'Mentorship meetings', route: '/meetings', description: 'Log meetings with your match and see what is coming up.' };
const meetingCheckIns: NavItem = { icon: 'clipboard', label: 'Meeting check-ins', route: '/feedback/meetings', description: 'Tell the program how your recent meetings went.' };
const scorecard: NavItem = { icon: 'award', label: 'My scorecard', route: '/scorecard', description: 'See how mentees rate your mentoring, week by week.' };
const events: NavItem = { icon: 'calendar', label: 'Events', route: '/events', description: 'Register for workshops and sessions, and show your check-in pass.' };
const eventFeedback: NavItem = { icon: 'message', label: 'Event feedback', route: '/feedback', description: 'Answer short surveys for events you attended.' };
const manageEvents: NavItem = { icon: 'calendar-plus', label: 'Manage events', route: '/events/manage', description: 'Create and publish events, then record attendance.' };
const opportunities: NavItem = { icon: 'briefcase', label: 'Browse opportunities', route: '/opportunities', description: 'Find internships and roles that match your skills.' };
const manageOpportunities: NavItem = { icon: 'briefcase', label: 'Manage opportunities', route: '/opportunities', description: 'Publish, preview and close opportunities on the board.' };
const referrals: NavItem = { icon: 'share', label: 'Referrals', route: '/referrals', description: 'Ask for, review and track referrals to IBM roles.' };
const programFeedback: NavItem = { icon: 'star', label: 'Program feedback', route: '/program-feedback', description: 'Share how the mentorship program worked for you.' };
const recommendations: NavItem = { icon: 'sparkles', label: 'Mentor recommendations', route: '/matching', description: 'Review match requests and Bob’s ranked mentors.' };
const scoringVersions: NavItem = { icon: 'sliders', label: 'Scoring versions', route: '/matching/scoring-versions', description: 'Preview and publish the mentor scoring formula.' };
const offboarding: NavItem = { icon: 'user-minus', label: 'Mentor offboarding', route: '/offboarding', description: 'Handle leave, withdrawals and mentee reassignment.' };
const analytics: NavItem = { icon: 'chart', label: 'Participation analytics', route: '/analytics', description: 'Track participation and outcomes across the pilot.' };
const feedbackReview: NavItem = { icon: 'inbox', label: 'Program feedback review', route: '/program-feedback/review', description: 'Read program survey results and comment summaries.' };
const directory: NavItem = { icon: 'users', label: 'Contact directory', route: '/directory', description: 'Find the people you can contact in the pilot.' };
const notifications: NavItem = { icon: 'bell', label: 'Notifications', route: '/notifications', description: 'Catch up on updates about your events and matches.' };

const people: NavGroup = { label: 'People and updates', items: [directory, notifications] };

/** Navigation for each pilot role, in the order participants use the tools. */
export const navigationByRole: Readonly<Record<PilotRoleName, readonly NavGroup[]>> = {
  Student: [
    { label: 'Mentorship', items: [menteeProfile, meetings, meetingCheckIns] },
    { label: 'Events', items: [events, eventFeedback] },
    { label: 'Careers', items: [opportunities, referrals] },
    { label: 'Program', items: [programFeedback] },
    people,
  ],
  Mentor: [
    { label: 'Mentorship', items: [mentorProfile, meetings, scorecard] },
    { label: 'Events', items: [events, eventFeedback] },
    { label: 'Careers', items: [referrals] },
    { label: 'Program', items: [programFeedback] },
    people,
  ],
  IbmProgramAdministrator: [
    { label: 'Matching', items: [recommendations, scoringVersions, offboarding] },
    { label: 'Events', items: [manageEvents] },
    { label: 'Careers', items: [manageOpportunities] },
    { label: 'Insights', items: [analytics, feedbackReview] },
    people,
  ],
  UniversityAdministrator: [
    { label: 'Events', items: [manageEvents] },
    { label: 'Insights', items: [analytics] },
    people,
  ],
};

export function navigationFor(role: string | null | undefined): readonly NavGroup[] {
  return role && Object.hasOwn(navigationByRole, role) ? navigationByRole[role as PilotRoleName] : [];
}
