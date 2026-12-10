export const pilotRoles = [
  { name: 'Student', label: 'Student (Mentee)', route: 'student' },
  { name: 'Mentor', label: 'Mentor', route: 'mentor' },
  { name: 'IbmProgramAdministrator', label: 'IBM Program Administrator', route: 'ibm-program-administrator' },
  { name: 'UniversityAdministrator', label: 'University Administrator', route: 'university-administrator' },
] as const;

export type PilotRoleName = (typeof pilotRoles)[number]['name'];

export function pilotRoleLabel(role: string | null | undefined): string {
  return pilotRoles.find(candidate => candidate.name === role)?.label ?? '';
}
