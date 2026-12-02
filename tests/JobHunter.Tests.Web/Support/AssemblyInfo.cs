// El host de test fija JOBHUNTER_DATA_DIR por proceso: serializamos para evitar carreras.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
