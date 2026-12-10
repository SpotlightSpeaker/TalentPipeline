-- A reassignment case ranking keeps mentors the mentee asked to replace (for the administrator) in addition to the
-- three best other mentors, so a ranking can hold more than three candidates.
ALTER TABLE dbo.MentorRankingCandidates DROP CONSTRAINT CK_MentorRankingCandidates_Rank;
ALTER TABLE dbo.MentorRankingCandidates ADD CONSTRAINT CK_MentorRankingCandidates_Rank CHECK (Rank >= 1);
