import { provideHttpClient } from '@angular/common/http';
import { bootstrapApplication } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { AuthPage } from './app/auth.page';
import { DashboardPage } from './app/dashboard.page';
import { MentorProfilePage } from './app/mentor-profile.page';
import { AppShell } from './app/shell/app-shell';

void bootstrapApplication(AppShell, {
  providers: [
    provideHttpClient(),
    provideRouter([
      { path: '', pathMatch: 'full', redirectTo: 'sign-in' },
      { path: 'sign-in', component: AuthPage, title: 'Sign in | Talent Pipeline' },
      { path: 'register', component: AuthPage, title: 'Create your account | Talent Pipeline' },
      { path: 'forgot-password', loadComponent: () => import('./app/password/forgot-password.page').then(m => m.ForgotPasswordPage),
        title: 'Reset your password | Talent Pipeline' },
      { path: 'reset-password', loadComponent: () => import('./app/password/reset-password.page').then(m => m.ResetPasswordPage),
        title: 'Choose a new password | Talent Pipeline' },
      { path: 'change-password', loadComponent: () => import('./app/password/change-password.page').then(m => m.ChangePasswordPage),
        title: 'Change your password | Talent Pipeline' },
      { path: 'dashboard/:role', component: DashboardPage, title: 'Dashboard | Talent Pipeline' },
      { path: 'mentee-profile', loadComponent: () => import('./app/mentee-profile.page').then(page => page.MenteeProfilePage),
        title: 'Mentee profile | Talent Pipeline' },
      { path: 'matching', loadComponent: () => import('./app/matching/mentor-recommendations.page').then(m => m.MentorRecommendationsPage),
        title: 'Mentor recommendations | Talent Pipeline' },
      { path: 'matching/scoring-versions', loadComponent: () => import('./app/matching/scoring-versions.page').then(m => m.ScoringVersionsPage),
        title: 'Mentor scoring versions | Talent Pipeline' },
      { path: 'events/manage/:id/attendance', loadComponent: () => import('./app/events/attendance.page').then(m => m.AttendancePage), title: 'Record attendance | Talent Pipeline' },
      { path: 'events/manage', loadComponent: () => import('./app/events/manage-events.page').then(m => m.ManageEventsPage), title: 'Manage events | Talent Pipeline' },
      { path: 'events', loadComponent: () => import('./app/events/events.page').then(m => m.EventsPage), title: 'Events | Talent Pipeline' },
      { path: 'notifications', loadComponent: () => import('./app/events/notifications.page').then(m => m.NotificationsPage), title: 'Notifications | Talent Pipeline' },
      { path: 'directory', loadComponent: () => import('./app/contacts/contact-directory.page').then(m => m.ContactDirectoryPage), title: 'Contact directory | Talent Pipeline' },
      { path: 'meetings', loadComponent: () => import('./app/feedback/meetings.page').then(m => m.MeetingsPage), title: 'Mentorship meetings | Talent Pipeline' },
      { path: 'feedback/meetings/:id', loadComponent: () => import('./app/feedback/meeting-feedback.page').then(m => m.MeetingFeedbackPage), title: 'Meeting check-in | Talent Pipeline' },
      { path: 'feedback/meetings', loadComponent: () => import('./app/feedback/meeting-feedback.page').then(m => m.MeetingFeedbackPage), title: 'Meeting check-ins | Talent Pipeline' },
      { path: 'feedback/:id', loadComponent: () => import('./app/feedback/event-feedback.page').then(m => m.EventFeedbackPage), title: 'Event feedback | Talent Pipeline' },
      { path: 'feedback', loadComponent: () => import('./app/feedback/event-feedback.page').then(m => m.EventFeedbackPage), title: 'Event feedback | Talent Pipeline' },
      { path: 'program-feedback/review', loadComponent: () => import('./app/feedback/program-feedback-review.page').then(m => m.ProgramFeedbackReviewPage), title: 'Program feedback review | Talent Pipeline' },
      { path: 'program-feedback/:id', loadComponent: () => import('./app/feedback/program-feedback.page').then(m => m.ProgramFeedbackPage), title: 'Program feedback | Talent Pipeline' },
      { path: 'program-feedback', loadComponent: () => import('./app/feedback/program-feedback.page').then(m => m.ProgramFeedbackPage), title: 'Program feedback | Talent Pipeline' },
      { path: 'scorecard', loadComponent: () => import('./app/feedback/mentor-scorecard.page').then(m => m.MentorScorecardPage), title: 'My scorecard | Talent Pipeline' },
      { path: 'mentor-profile', component: MentorProfilePage, title: 'Mentor profile | Talent Pipeline' },
      { path: 'offboarding/cases/:id', loadComponent: () => import('./app/offboarding/reassignment-case.page').then(m => m.ReassignmentCasePage), title: 'Reassignment case | Talent Pipeline' },
      { path: 'offboarding', loadComponent: () => import('./app/offboarding/mentor-offboarding.page').then(m => m.MentorOffboardingPage), title: 'Mentor offboarding | Talent Pipeline' },
      { path: 'analytics', loadComponent: () => import('./app/analytics/participation.page').then(m => m.ParticipationPage), title: 'Participation analytics | Talent Pipeline' },
      { path: 'referrals', loadComponent: () => import('./app/referrals/referrals.page').then(m => m.ReferralsPage), title: 'Referrals | Talent Pipeline' },
      { path: 'opportunities', loadComponent: () => import('./app/opportunities.page').then(m => m.OpportunitiesPage), title: 'Opportunities | Talent Pipeline' },
      { path: '**', redirectTo: 'sign-in' },
    ]),
  ],
});
