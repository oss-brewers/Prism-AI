// Build (design 12, section 6.3): solutions, a solution, and a design.
import { Route, Routes } from 'react-router';
import DesignPage from './DesignPage';
import SolutionPage from './SolutionPage';
import SolutionsList from './SolutionsList';

export default function SolutionsArea() {
  return (
    <Routes>
      <Route index element={<SolutionsList />} />
      <Route path=":solution" element={<SolutionPage />} />
      <Route path=":solution/designs/:design" element={<DesignPage />} />
    </Routes>
  );
}
