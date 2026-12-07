import { Navigate, Outlet, Route, Routes, useLocation } from 'react-router-dom'
import { FinancialPage } from '../features/financial/FinancialPage'
import { CategoryDetailsPage, EntryDetailsPage } from '../features/financial/FinancialDetailsPage'
import { PeopleDetailsPage } from '../features/people/pages/PeopleDetailsPage'
import { SpeciesDetailsPage } from '../features/species/pages/SpeciesDetailsPage'
import { BreedDetailsPage } from '../features/breeds/pages/BreedDetailsPage'
import { VarietyDetailsPage } from '../features/varieties/pages/VarietyDetailsPage'
import { CompareAnimalsPage } from '../features/animals/analytics/CompareAnimalsPage'
import { AnimalDetailsPage } from '../features/animals/pages/AnimalDetailsPage'
import { AnimalQrPage } from '../features/animals/field/AnimalQrPage'
import { AnimalFieldSheetPage } from '../features/animals/field/AnimalFieldSheetPage'
import { animalQrPath, destinationAfterLogin, isAnimalQrToken } from '../features/animals/field/animalQrNavigation'
import { AnimalRelatedDetailsPage } from '../features/animals/pages/AnimalRelatedDetailsPage'
import { AuthenticatedHomePage } from '../features/auth/pages/AuthenticatedHomePage'
import { AnimalFormPage } from '../features/animals/pages/AnimalFormPage'
import { AnimalsListPage } from '../features/animals/pages/AnimalsListPage'
import { LoginPage } from '../features/auth/pages/LoginPage'
import { EnrollmentPage } from '../features/auth/pages/EnrollmentPage'
import { PlanPreviewPage } from '../features/auth/pages/PlanPreviewPage'
import { useAuth } from '../features/auth/hooks/useAuth'
import { BreedFormPage } from '../features/breeds/pages/BreedFormPage'
import { BreedsListPage } from '../features/breeds/pages/BreedsListPage'
import { PeopleFormPage } from '../features/people/pages/PeopleFormPage'
import { PeopleListPage } from '../features/people/pages/PeopleListPage'
import { SpeciesFormPage } from '../features/species/pages/SpeciesFormPage'
import { SpeciesListPage } from '../features/species/pages/SpeciesListPage'
import { VarietiesListPage } from '../features/varieties/pages/VarietiesListPage'
import { VarietyFormPage } from '../features/varieties/pages/VarietyFormPage'
import { BreedingListPage } from '../features/breedings/BreedingListPage'
import { BreedingFormPage } from '../features/breedings/BreedingFormPage'
import { BreedingDetailsPage } from '../features/breedings/BreedingDetailsPage'
import { ReproductiveCycleListPage } from '../features/reproductive-cycles/ReproductiveCycleListPage'
import { ReproductiveCycleFormPage } from '../features/reproductive-cycles/ReproductiveCycleFormPage'
import { ReproductiveCycleDetailsPage } from '../features/reproductive-cycles/ReproductiveCycleDetailsPage'
import { OffspringListPage } from '../features/offspring/OffspringListPage'
import { OffspringFormPage } from '../features/offspring/OffspringFormPage'
import { OffspringDetailsPage } from '../features/offspring/OffspringDetailsPage'
import { PropertiesListPage } from '../features/properties/PropertiesListPage'
import { PropertyFormPage } from '../features/properties/PropertyFormPage'
import { PropertyDetailsPage } from '../features/properties/PropertyDetailsPage'
import { ItemsPage, ItemFormPage, ItemDetailsPage, CategoriesPage, ConversionFormPage } from '../features/formulation/CatalogPages'
import { ProfileFormPage, ProfileDetailsPage } from '../features/formulation/ProfilePages'
import { RecipesPage, RecipeHeaderFormPage, RecipeDetailsPage, RecipeVersionFormPage, RecipeVersionDetailsPage } from '../features/formulation/RecipePages'
import { FormulationPage, SimulationFormPage, SimulationDetailsPage, ComparisonDetailsPage } from '../features/formulation/SimulationPages'
import { OptimizationDetailsPage, OptimizationsPage } from '../features/optimization/OptimizationPages'
import { OptimizationFormPage } from '../features/optimization/OptimizationForm'
import { optimizationPath } from '../features/optimization/api'
import { InventoryListPage, LocalDetailsPage, LoteDetailsPage, EventDetailsPage } from '../features/inventory/InventoryPages'
import { LocalFormPage, LoteFormPage, InventoryStatePage } from '../features/inventory/InventoryForms'
import { InventoryOperationPage } from '../features/inventory/InventoryOperationPage'
import { OrderDetailsPage, OrderFormPage, OrdersPage, ProductionReconciliationPage } from '../features/production/OrderPages'
import { OrderActionPage } from '../features/production/OrderActionPage'
import { ProductionGenealogyPage } from '../features/production/GenealogyPage'
import { EggCandidatesPage } from '../features/egg-bridge/EggCandidatesPage'
import { EggAdministrationPage } from '../features/egg-bridge/EggAdministrationPage'
import { EggGroupDetailsPage, EggGroupsPage, EggReconciliationPage } from '../features/egg-bridge/EggGroupPages'
import { CostReferencesPage, CostReferenceDetailsPage, CostReferenceFormPage } from '../features/material-costs/ReferencePages'
import { CostLotsPage, CostLotPage, CostEvidencePage, CostEvaluationsPage, CostEvaluationPage, CostEvaluationFormPage, CostEstimateFormPage, CostEstimatePage, CostExecutionPage, CostReconciliationPage } from '../features/material-costs/CostPages'
import { LicensedApp } from '../features/auth/navigation/LicensedApp'

function ApplicationLoading() {
  return (
    <main className="flex min-h-screen items-center justify-center px-6" role="status">
      <p className="text-sm font-medium text-slate-600">Carregando sessão…</p>
    </main>
  )
}

function ProtectedRoute() {
  const { isAuthenticated } = useAuth()
  const { pathname, hash } = useLocation()
  const token = hash.slice(1)
  const loginPath = pathname === animalQrPath && isAnimalQrToken(token) ? `/login#animal-qr=${token}` : '/login'

  return isAuthenticated ? <LicensedApp /> : <Navigate replace to={loginPath} />
}

function AnonymousRoute() {
  const { isAuthenticated } = useAuth()
  const { pathname, hash } = useLocation()

  return isAuthenticated ? <Navigate replace to={pathname === '/login' ? destinationAfterLogin(hash) : '/'} /> : <Outlet />
}

export function AppRoutes({ readNavigationState }: { readNavigationState?: (state: unknown) => unknown }) {
  const { isInitializing } = useAuth()
  const location = useLocation()

  if (isInitializing) {
    return <ApplicationLoading />
  }

  return (
    <Routes location={readNavigationState ? { ...location, state: readNavigationState(location.state) } : undefined}>
      <Route element={<PlanPreviewPage />} path="/conhecer" />
      <Route element={<AnonymousRoute />}>
        <Route element={<LoginPage />} path="/login" />
        <Route element={<EnrollmentPage />} path="/cadastro" />
      </Route>
      <Route element={<ProtectedRoute />}>
        <Route element={<AuthenticatedHomePage />} path="/" />
        <Route element={<Navigate replace to="/estoque/saldos" />} path="/estoque" />
        <Route element={<InventoryListPage key="saldos" resource="saldos" />} path="/estoque/saldos" />
        <Route element={<InventoryListPage key="locais" resource="locais" />} path="/estoque/locais" />
        <Route element={<LocalFormPage />} path="/estoque/locais/novo" />
        <Route element={<LocalDetailsPage />} path="/estoque/locais/:id" />
        <Route element={<LocalFormPage />} path="/estoque/locais/:id/editar" />
        <Route element={<InventoryStatePage kind="locais" />} path="/estoque/locais/:id/comandos/:command" />
        <Route element={<InventoryListPage key="lotes" resource="lotes" />} path="/estoque/lotes" />
        <Route element={<LoteFormPage />} path="/estoque/lotes/novo" />
        <Route element={<LoteDetailsPage />} path="/estoque/lotes/:id" />
        <Route element={<LoteFormPage />} path="/estoque/lotes/:id/editar" />
        <Route element={<InventoryStatePage kind="lotes" />} path="/estoque/lotes/:id/comandos/:command" />
        <Route element={<InventoryListPage key="movimentos" resource="movimentos" />} path="/estoque/movimentos" />
        <Route element={<EventDetailsPage />} path="/estoque/movimentos/:id" />
        <Route element={<InventoryListPage key="reconciliacao" resource="reconciliacao" />} path="/estoque/reconciliacao" />
        <Route element={<InventoryOperationPage key="operation" />} path="/estoque/operacoes/:type" />
        <Route element={<Navigate replace to="/custos-materiais/referencias" />} path="/custos-materiais" />
        <Route element={<CostReferencesPage />} path="/custos-materiais/referencias" />
        <Route element={<CostReferenceFormPage />} path="/custos-materiais/referencias/nova" />
        <Route element={<CostReferenceDetailsPage />} path="/custos-materiais/referencias/:id" />
        <Route element={<CostReferenceFormPage />} path="/custos-materiais/referencias/:id/substituir" />
        <Route element={<CostLotsPage />} path="/custos-materiais/lotes" />
        <Route element={<CostLotPage />} path="/custos-materiais/lotes/:id" />
        <Route element={<CostEvidencePage />} path="/custos-materiais/evidencias/:id" />
        <Route element={<CostEvaluationsPage />} path="/custos-materiais/avaliacoes" />
        <Route element={<CostEvaluationFormPage />} path="/custos-materiais/avaliacoes/nova" />
        <Route element={<CostEvaluationPage />} path="/custos-materiais/avaliacoes/:id" />
        <Route element={<CostEvaluationFormPage />} path="/custos-materiais/avaliacoes/:id/compensar" />
        <Route element={<CostEstimateFormPage />} path="/custos-materiais/estimativas/nova" />
        <Route element={<CostEstimatePage />} path="/custos-materiais/estimativas/:id" />
        <Route element={<CostExecutionPage />} path="/custos-materiais/execucoes/:id" />
        <Route element={<CostReconciliationPage />} path="/custos-materiais/reconciliacao" />
        <Route element={<ItemsPage />} path="/itens" />
        <Route element={<OrdersPage />} path="/producao/ordens" />
        <Route element={<OrderFormPage />} path="/producao/ordens/nova" />
        <Route element={<ProductionReconciliationPage />} path="/producao/ordens/reconciliacao" />
        <Route element={<OrderDetailsPage />} path="/producao/ordens/:id" />
        <Route element={<OrderFormPage />} path="/producao/ordens/:id/editar" />
        <Route element={<OrderActionPage />} path="/producao/ordens/:id/acoes/:action" />
        <Route element={<ProductionGenealogyPage />} path="/producao/genealogia/:loteId" />
        <Route element={<EggCandidatesPage />} path="/producao/ponte-ovos" />
        <Route element={<EggAdministrationPage />} path="/producao/ponte-ovos/administracao" />
        <Route element={<EggGroupsPage />} path="/producao/ponte-ovos/grupos" />
        <Route element={<EggGroupDetailsPage />} path="/producao/ponte-ovos/grupos/:id" />
        <Route element={<EggReconciliationPage />} path="/producao/ponte-ovos/conciliacao" />
        <Route element={<ItemFormPage />} path="/itens/novo" />
        <Route element={<CategoriesPage />} path="/itens/categorias" />
        <Route element={<ItemDetailsPage />} path="/itens/:id" />
        <Route element={<ItemFormPage />} path="/itens/:id/editar" />
        <Route element={<ConversionFormPage />} path="/itens/:id/conversoes/nova" />
        <Route element={<ProfileFormPage />} path="/itens/:id/perfis/novo" />
        <Route element={<ProfileDetailsPage />} path="/producao/perfis/:profileId" />
        <Route element={<ProfileFormPage />} path="/producao/perfis/:profileId/editar" />
        <Route element={<RecipesPage />} path="/producao/receitas" />
        <Route element={<RecipeHeaderFormPage />} path="/producao/receitas/nova" />
        <Route element={<RecipeDetailsPage />} path="/producao/receitas/:id" />
        <Route element={<RecipeHeaderFormPage />} path="/producao/receitas/:id/editar" />
        <Route element={<RecipeVersionFormPage />} path="/producao/receitas/:id/versoes/nova" />
        <Route element={<RecipeVersionDetailsPage />} path="/producao/receitas/versoes/:versionId" />
        <Route element={<RecipeVersionFormPage />} path="/producao/receitas/versoes/:versionId/editar" />
        <Route element={<FormulationPage />} path="/producao/formulacao" />
        <Route element={<SimulationFormPage />} path="/producao/formulacao/nova" />
        <Route element={<SimulationDetailsPage />} path="/producao/formulacao/:simulationId" />
        <Route element={<ComparisonDetailsPage />} path="/producao/formulacao/comparacoes/:comparisonId" />
        <Route element={<OptimizationsPage />} path={optimizationPath} />
        <Route element={<OptimizationFormPage />} path={`${optimizationPath}/nova`} />
        <Route element={<OptimizationDetailsPage />} path={`${optimizationPath}/:optimizationId`} />
        <Route element={<PropertiesListPage />} path="/propriedades" />
        <Route element={<PropertyFormPage />} path="/propriedades/nova" />
        <Route element={<PropertyFormPage />} path="/propriedades/:id/editar" />
        <Route element={<PropertyDetailsPage />} path="/propriedades/:id" />
        <Route element={<FinancialPage />} path="/financeiro" />
        <Route element={<CategoryDetailsPage />} path="/financeiro/categorias/:id" />
        <Route element={<EntryDetailsPage />} path="/financeiro/lancamentos/:id" />
        <Route element={<PeopleDetailsPage />} path="/pessoas/:id" />
        <Route element={<SpeciesDetailsPage />} path="/especies/:id" />
        <Route element={<BreedDetailsPage />} path="/racas/:id" />
        <Route element={<VarietyDetailsPage />} path="/variedades/:id" />
        <Route element={<AnimalQrPage />} path={animalQrPath} />
        <Route element={<AnimalFieldSheetPage />} path="/animais/:id/ficha-campo" />
        <Route element={<AnimalDetailsPage />} path="/animais/:id" />
        <Route element={<AnimalRelatedDetailsPage section="identificacoes" />} path="/animais/:animalId/identificacoes/:recordId" />
        <Route element={<AnimalRelatedDetailsPage section="registros" />} path="/animais/:animalId/registros/:recordId" />
        <Route element={<AnimalRelatedDetailsPage section="pesagens" />} path="/animais/:animalId/pesagens/:recordId" />
        <Route element={<AnimalRelatedDetailsPage section="producoes-ovos" />} path="/animais/:animalId/producoes-ovos/:recordId" />
        <Route element={<AnimalRelatedDetailsPage section="imagens" />} path="/animais/:animalId/imagens/:recordId" />
        <Route element={<AnimalRelatedDetailsPage section="imagens" kind="variedades" />} path="/variedades/:varietyId/imagens/:recordId" />
        <Route element={<PeopleListPage />} path="/pessoas" />
        <Route element={<PeopleFormPage />} path="/pessoas/nova" />
        <Route element={<PeopleFormPage />} path="/pessoas/:id/editar" />
        <Route element={<SpeciesListPage />} path="/especies" />
        <Route element={<SpeciesFormPage />} path="/especies/nova" />
        <Route element={<SpeciesFormPage />} path="/especies/:id/editar" />
        <Route element={<BreedsListPage />} path="/racas" />
        <Route element={<BreedFormPage />} path="/racas/nova" />
        <Route element={<BreedFormPage />} path="/racas/:id/editar" />
        <Route element={<VarietiesListPage />} path="/variedades" />
        <Route element={<VarietyFormPage />} path="/variedades/nova" />
        <Route element={<VarietyFormPage />} path="/variedades/:id/editar" />
        <Route element={<AnimalsListPage />} path="/animais" />
        <Route element={<CompareAnimalsPage />} path="/animais/comparar" />
        <Route element={<AnimalFormPage />} path="/animais/nova" />
        <Route element={<AnimalFormPage />} path="/animais/:id/editar" />
        <Route element={<BreedingListPage />} path="/cruzamentos" />
        <Route element={<BreedingFormPage />} path="/cruzamentos/novo" />
        <Route element={<BreedingDetailsPage />} path="/cruzamentos/:id" />
        <Route element={<BreedingFormPage />} path="/cruzamentos/:id/editar" />
        <Route element={<ReproductiveCycleListPage />} path="/ciclos-reprodutivos" />
        <Route element={<ReproductiveCycleFormPage />} path="/ciclos-reprodutivos/novo" />
        <Route element={<ReproductiveCycleDetailsPage />} path="/ciclos-reprodutivos/:id" />
        <Route element={<ReproductiveCycleFormPage />} path="/ciclos-reprodutivos/:id/editar" />
        <Route element={<OffspringListPage />} path="/proles" />
        <Route element={<OffspringFormPage />} path="/proles/nova" />
        <Route element={<OffspringDetailsPage />} path="/proles/:id" />
        <Route element={<OffspringFormPage />} path="/proles/:id/editar" />
        <Route element={<Navigate replace to="/" />} path="*" />
      </Route>
    </Routes>
  )
}
