// CBS + Payments screens (spec §8.7). The export names are the ones App.tsx already routes to.
export { AccountsPage as CbsHomePage } from './AccountsPage';                       // W-CBS-02, 03, 04
export { TransferPage as CbsPaymentsPage } from './TransferPage';                    // W-CBS-05, 06
export { BeneficiariesPage as CbsBeneficiariesPage } from './BeneficiariesPage';     // W-CBS-07
export { ApprovalsPage as CbsApprovalsPage, MandatesPage as CbsMandatesPage } from './CompanyPages'; // W-CBS-08, 09
export { AccountsBackofficePage as CbsAccountsBackofficePage } from './AccountsBackofficePage';     // W-CBS-10
